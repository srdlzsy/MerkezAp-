using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaHareketAktarimi;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.KasaHareketAktarimi;

public sealed class SalesComparisonSqlServerTests
{
    [SqlServerFact]
    public async Task BranchesFromAnySourceRemainVisibleWithoutMultiplyingTotals()
    {
        await using var db = await TemporarySqlServerDatabase.CreateAsync();
        await using var mikro = new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>()
            .UseSqlServer(db.ConnectionString).Options);
        await using var furpa = new FurpaDbContext(new DbContextOptionsBuilder<FurpaDbContext>()
            .UseSqlServer(db.ConnectionString).Options);
        await mikro.Database.ExecuteSqlRawAsync("""
            CREATE TABLE DEPOLAR(dep_no int, dep_adi nvarchar(40));
            CREATE TABLE STOK_HAREKETLERI(sth_cikis_depo_no int, sth_evrakno_seri varchar(10),
                sth_tip int, sth_cins int, sth_evraktip int, sth_normal_iade int, sth_tarih date,
                sth_tutar money, sth_vergi money, sth_iskonto1 money, sth_iskonto2 money,
                sth_iskonto3 money, sth_iskonto4 money, sth_iskonto5 money, sth_iskonto6 money);
            CREATE TABLE CARI_HESAP_HAREKETLERI(cha_create_user int, cha_tarihi date, cha_meblag money,
                cha_evrak_tip int, cha_pos_hareketi int, cha_evrakno_seri varchar(10), cha_tip int,
                cha_cinsi int, cha_special1 varchar(10), cha_kod varchar(10), cha_aciklama varchar(50));
            CREATE TABLE PosFaturas(FaturaGuid int PRIMARY KEY, Sube nvarchar(50), KasaNo int, BelgeTuru nvarchar(50), Tarih date,
                Toplam money, ToplamKdv money);
            CREATE TABLE PosFaturaSatirs(FaturaGuid int, Sube nvarchar(3), Tarih date, NetTutar money, KdvTutari money);
            CREATE TABLE PosFaturaOdemes(Sube nvarchar(50), Tarih date, OdemeTipi nvarchar(50), Tutar money);
            INSERT DEPOLAR VALUES (101,'A'),(102,'B'),(103,'C'),(104,'D'),(105,'E'),(106,'F'),(107,'G');
            INSERT STOK_HAREKETLERI VALUES
                (101,'PS101',1,1,4,0,'20261226',100,10,0,0,0,0,0,0),
                (102,'PS102',1,1,4,0,'20261226',20,2,1,0,0,0,0,0);
            INSERT CARI_HESAP_HAREKETLERI VALUES
                (101,'20261226',110,63,0,'PS101',0,0,'','',''),
                (103,'20261226',30,63,0,'PS103',0,0,'','',''),
                (1,'20261226',40,0,0,'X',1,5,'','104','Kasa 4 Z'),
                (1,'20261226',90,0,0,'X',1,5,'NEW','104','Kasa 4 Z');
            INSERT PosFaturas VALUES (1,101,1,1,'20261226',100,10),(2,105,2,3,'20261226',50,5);
            INSERT PosFaturaSatirs VALUES (1,101,'20261226',70,7),(1,101,'20261226',30,3),
                (2,106,'20261226',60,6),(1,101,'20261227',10,1);
            INSERT PosFaturaOdemes VALUES ('101','20261226','4',10),('0107','20261226','04',70),
                ('x','20261226','4',31),('107','20261226','x',40);
            """);

        var service = new KasaHareketAktarimiService(furpa, mikro, new ConfigurationBuilder().Build(), null!);
        var date = new DateTime(2026, 12, 26);
        var report = await service.GetSalesComparisonAsync(new(date, null), default);
        const string script = "KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql";
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "docs", script)))
            root = root.Parent;
        Assert.NotNull(root);
        var sql = await File.ReadAllTextAsync(Path.Combine(root.FullName, "docs", script));
        var name = furpa.Database.GetDbConnection().Database;
        Assert.StartsWith("FurpaTest_", name);
        sql = sql.Replace("N'Furpa'", $"N'{name}'");
        await furpa.Database.ExecuteSqlRawAsync(sql);
        await furpa.Database.ExecuteSqlRawAsync(sql);
        var indexed = await service.GetSalesComparisonAsync(new(date, null), default);
        Assert.Equal(report.Rows.ToArray(), indexed.Rows.ToArray());
        var rows = report.Rows.ToDictionary(x => x.BranchNo);
        Assert.Equal(7, rows.Count);
        Assert.Equal(110m, rows[101].RetailStockAmount);
        Assert.Equal(110m, rows[101].RetailTransferredAmount);
        Assert.Equal(110m, rows[101].SourceHeaderAmount);
        Assert.Equal(21m, rows[102].RetailStockAmount);
        Assert.Equal(30m, rows[103].CurrentAccountAmount);
        Assert.Equal(40m, rows[104].ZReportAmount);
        Assert.Equal(55m, rows[105].SourceHeaderAmount);
        Assert.Equal(66m, rows[106].InvoiceTransferredAmount);
        Assert.Equal(70m, rows[107].CheckAmount);
        foreach (var row in rows.Values)
        {
            var one = await service.GetSalesComparisonAsync(new(date, row.BranchNo), default);
            Assert.Equal(row, Assert.Single(one.Rows));
        }
        Assert.Empty((await service.GetSalesComparisonAsync(new(date.AddDays(-1), null), default)).Rows);
    }
}
