using FurpaMerkezApi.Application.Modules.RaporIslemleri.StokRaporlari;
using FurpaMerkezApi.Infrastructure.Modules.RaporIslemleri.StokRaporlari;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.RaporIslemleri.StokRaporlari;

public sealed class StockReportsSqlServerTests
{
    private static readonly DateTime Day = new(2026,12,24);

    [SqlServerFact]
    public async Task CategoryAndPeriodReports_SubtractInputReturns_RespectScopeFiltersAndOverlappingPeriods()
    {
        await using var database=await TemporarySqlServerDatabase.CreateAsync();
        await SeedAsync(database.ConnectionString);
        await using var db=new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>().UseSqlServer(database.ConnectionString).Options);
        var service=new StockReportsUseCase(db);
        var category=Assert.Single(await service.GetCategorySalesAnalysisAsync(
            new(116,Day,Day,"01.02",100,"ELMA","99"),CancellationToken.None));
        Assert.Equal(8,category.Quantity);
        Assert.Equal(80,category.TotalAmount);
        Assert.Empty(await service.GetCategorySalesAnalysisAsync(new(116,Day,Day,"01",100,"%","99"),CancellationToken.None));
        Assert.Empty(await service.GetCategorySalesAnalysisAsync(new(116,Day,Day,"01",100,null,"98"),CancellationToken.None));
        var request=new YearSalesComparisonRequest(116,Day,Day,"category","01.02",100,Day,Day,"segment");
        var period=Assert.Single(await service.GetYearSalesComparisonAsync(request,CancellationToken.None));
        Assert.Equal("01.02.08",period.StockCode);
        Assert.Equal(12,period.CurrentQuantity);
        Assert.Equal(period.CurrentQuantity,period.PreviousQuantity);
        Assert.Equal(0,period.AmountDifference);
        var previous=Assert.Single(await service.GetYearSalesComparisonAsync(
            request with { PreviousStartDate=null,PreviousEndDate=null,GroupBy="stock",FilterType="stock",FilterValue="A" },CancellationToken.None));
        Assert.Equal(3,previous.PreviousQuantity);
        await Assert.ThrowsAsync<ArgumentException>(()=>service.GetYearSalesComparisonAsync(
            request with {PreviousEndDate=null},CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(()=>service.GetYearSalesComparisonAsync(
            request with {PreviousEndDate=Day.AddDays(-1)},CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(()=>service.GetYearSalesComparisonAsync(
            request with {GroupBy="unsupported"},CancellationToken.None));
    }

    [SqlServerFact]
    public async Task Prices_SelectLatestMatchingRows_UseBranchPriceAndFallbackOnlyWhenMissing()
    {
        await using var database=await TemporarySqlServerDatabase.CreateAsync();
        await SeedAsync(database.ConnectionString);
        await using var db=new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>().UseSqlServer(database.ConnectionString).Options);
        var service=new StockReportsUseCase(db);
        var row=Assert.Single(await service.GetBranchPriceDifferencesAsync(new(116,null,100),CancellationToken.None));
        Assert.Equal(15,row.BranchPrice);
        Assert.Equal(10,row.MainWarehousePrice);
        Assert.Equal(1,row.PriceListNo);
        var live=await service.GetLiveStockAndPriceAsync(new("A",null),CancellationToken.None);
        Assert.Equal("A",live.StockCode);
        Assert.Equal(15,Assert.Single(live.Branches,b=>b.WarehouseNo==116).SalesPrice);
        Assert.Equal(10,Assert.Single(live.Branches,b=>b.WarehouseNo==117).SalesPrice);
        var barcode=await service.GetLiveStockAndPriceAsync(new("8690000000001",116),CancellationToken.None);
        Assert.Equal(116,Assert.Single(barcode.Branches).WarehouseNo);
        Assert.Equal(15,barcode.Branches.Single().SalesPrice);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT STOK_SATIS_FIYAT_LISTELERI(sfiyat_stokkod,sfiyat_deposirano,sfiyat_fiyati,sfiyat_lastup_date,sfiyat_iptal)
            VALUES('A',116,20,'20261225',1);
            """);
        Assert.Empty(await service.GetBranchPriceDifferencesAsync(new(116,null,100),CancellationToken.None));
        var closed=await service.GetLiveStockAndPriceAsync(new("A",116),CancellationToken.None);
        Assert.Equal(0,Assert.Single(closed.Branches).SalesPrice);
    }

    [SqlServerFact]
    public async Task FireReport_FiltersEverySourceByWarehouse_AndExcludesCancelledRows()
    {
        await using var database=await TemporarySqlServerDatabase.CreateAsync();
        await SeedAsync(database.ConnectionString);
        await using var db=new MikroDbContext(new DbContextOptionsBuilder<MikroDbContext>().UseSqlServer(database.ConnectionString).Options);
        var service=new StockReportsUseCase(db);
        var rows=await service.GetBranchOutageAnalysisAsync(new(DateOnly.FromDateTime(Day),DateOnly.FromDateTime(Day),116),CancellationToken.None);
        var row=Assert.Single(rows);
        Assert.Equal("SUBE 116",row.BranchName);
        Assert.Equal(5,row.OutageTotal);
        var all=await service.GetBranchOutageAnalysisAsync(new(DateOnly.FromDateTime(Day),DateOnly.FromDateTime(Day)),CancellationToken.None);
        Assert.Equal(2,all.Count);
    }

    private static async Task SeedAsync(string connectionString)
    {
        await using var connection=new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var cmd=connection.CreateCommand();
        cmd.CommandText="""
            CREATE TABLE STOKLAR(sto_kod nvarchar(25) PRIMARY KEY,sto_isim nvarchar(100),sto_kategori_kodu nvarchar(25),
              sto_model_kodu nvarchar(25),sto_marka_kodu nvarchar(25),sto_uretici_kodu nvarchar(25),sto_sat_cari_kod nvarchar(25),
              sto_urun_sorkod nvarchar(25),sto_altgrup_kod nvarchar(25),sto_iptal bit DEFAULT 0);
            CREATE TABLE STOK_HAREKETLERI(sth_stok_kod nvarchar(25),sth_tarih datetime,sth_create_date datetime DEFAULT GETDATE(),
              sth_tip int,sth_cins int,sth_normal_iade bit DEFAULT 0,sth_evraktip int,sth_giris_depo_no int,sth_cikis_depo_no int,
              sth_miktar float,sth_tutar float,sth_vergi float DEFAULT 0,sth_iskonto1 float DEFAULT 0,sth_iskonto2 float DEFAULT 0,
              sth_iskonto3 float DEFAULT 0,sth_iskonto4 float DEFAULT 0,sth_iskonto5 float DEFAULT 0,sth_iskonto6 float DEFAULT 0,
              sth_iptal bit DEFAULT 0,sth_pos_satis bit DEFAULT 1,sth_satirno int DEFAULT 0);
            CREATE TABLE STOK_DEPO_DETAYLARI(sdp_depo_kod nvarchar(25),sdp_depo_no int,sdp_sat_cari_kod nvarchar(25),sdp_UrunSorumlusuKodu nvarchar(25));
            CREATE TABLE STOK_KATEGORILERI(ktg_kod nvarchar(25) PRIMARY KEY,ktg_isim nvarchar(100));
            CREATE TABLE STOK_URETICILERI(urt_kod nvarchar(25),urt_ismi nvarchar(100));
            CREATE TABLE BARKOD_TANIMLARI(bar_stokkodu nvarchar(25),bar_kodu nvarchar(100),bar_master bit DEFAULT 1,
              bar_create_date datetime DEFAULT GETDATE(),bar_iptal bit DEFAULT 0);
            CREATE TABLE DEPOLAR(dep_no int PRIMARY KEY,dep_adi nvarchar(100),dep_tipi int DEFAULT 1,dep_bolge_kodu nvarchar(25));
            CREATE TABLE STOK_SATIS_FIYAT_LISTELERI(sfiyat_Guid uniqueidentifier DEFAULT NEWID(),sfiyat_stokkod nvarchar(25),
              sfiyat_deposirano int,sfiyat_listesirano int DEFAULT 1,sfiyat_birim_pntr int DEFAULT 1,sfiyat_odemeplan int DEFAULT 0,
              sfiyat_doviz int DEFAULT 0,sfiyat_iptal bit DEFAULT 0,sfiyat_fiyati float,sfiyat_lastup_date datetime,sfiyat_create_date datetime DEFAULT GETDATE());
            INSERT STOKLAR(sto_kod,sto_isim,sto_kategori_kodu,sto_model_kodu,sto_altgrup_kod)
              VALUES('A','ELMA','01.02.08.01','99','03.02'),('B','ARMUT','01.02.08.02','99','03.02');
            INSERT STOK_KATEGORILERI VALUES('01.02.08','SEGMENT'),('01.02.08.01','ELMA KATEGORI');
            INSERT BARKOD_TANIMLARI(bar_stokkodu,bar_kodu) VALUES('A','8690000000001');
            INSERT DEPOLAR(dep_no,dep_adi) VALUES(116,'SUBE 116'),(117,'SUBE 117');
            INSERT STOK_HAREKETLERI(sth_stok_kod,sth_tarih,sth_tip,sth_cins,sth_normal_iade,sth_evraktip,sth_giris_depo_no,sth_cikis_depo_no,sth_miktar,sth_tutar)
              VALUES('A','20261224',1,1,0,4,0,116,10,100),('A','20261224',0,1,1,16,116,0,2,20),
                    ('A','20261224',1,1,0,4,0,117,50,500),('A','20251224',1,1,0,4,0,116,3,30),
                    ('A','20261224',1,4,0,0,0,116,1,5),('A','20261224',1,4,0,0,0,117,1,10),
                    ('B','20261224',1,1,0,4,0,116,4,40),('A','20261225',1,1,0,4,0,116,500,5000);
            INSERT STOK_HAREKETLERI(sth_stok_kod,sth_tarih,sth_tip,sth_cins,sth_evraktip,sth_cikis_depo_no,sth_miktar,sth_tutar,sth_iptal)
              VALUES('A','20261224',1,4,0,116,1,1000,1);
            INSERT STOK_SATIS_FIYAT_LISTELERI(sfiyat_stokkod,sfiyat_deposirano,sfiyat_fiyati,sfiyat_lastup_date)
              VALUES('A',0,9,'20261220'),('A',0,10,'20261224'),('A',116,14,'20261220'),('A',116,15,'20261224');
            """;
        await cmd.ExecuteNonQueryAsync();
        cmd.CommandText="CREATE FUNCTION dbo.fn_depodakiMiktar(@stock nvarchar(25),@warehouse int,@date datetime) RETURNS float AS BEGIN RETURN @warehouse; END";
        await cmd.ExecuteNonQueryAsync();
    }
}
