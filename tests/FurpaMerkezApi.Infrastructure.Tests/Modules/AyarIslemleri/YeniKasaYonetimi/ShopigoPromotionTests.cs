using FurpaMerkezApi.Application.Modules.AyarIslemleri.YeniKasaYonetimi;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.YeniKasaYonetimi;
using FurpaMerkezApi.Infrastructure.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using FurpaMerkezApi.Infrastructure.Tests.OfflineSync;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AyarIslemleri.YeniKasaYonetimi;

public sealed class ShopigoPromotionTests
{
    private static DateTime Today => DateTime.SpecifyKind(DateTime.Today,DateTimeKind.Unspecified);
    private static PromotionInput Input(string code) => new("Deneme",code,Today,Today.AddDays(4),
        false,[11],new PromotionRule
        {
            Groups = [1], RequiredGroups = [1], DiscountedGroups = [2], Value = 10,
            MinPurchaseQuantity = 1, RequiredGroupQuantity = 1, DiscountedGroupQuantity = 1,
            MaxDiscountedQuantity = 1, DiscountedProductCode = "002", DiscountedInventoryName = "B",
            ProductDiscounts = [new("001",2,"001",1,"PERCENTAGE",100,"A","A")]
        });

    [Theory]
    [InlineData("PUF1",3)]
    [InlineData("PTI1",1)]
    [InlineData("PUI1",2)]
    [InlineData("PUI2",5)]
    [InlineData("PUI3",6)]
    public void KnownRulesRoundTrip(string code, int id)
    {
        var input = Input(code);
        ShopigoPromotionRules.Validate(input);
        var json = ShopigoPromotionRules.Encode(input,id);
        var parsed = input with { Rule = ShopigoPromotionRules.Decode(code,json) };
        ShopigoPromotionRules.Validate(parsed);
        Assert.Equal(json,ShopigoPromotionRules.Encode(parsed,id));
    }

    [Fact]
    public void GuardUnsupportedRulesAndScopes()
    {
        var input = Input("PUF1");
        Assert.Throws<ArgumentException>(() => ShopigoPromotionRules.Validate(Input("PUI4")));
        Assert.Throws<ArgumentException>(() => ShopigoPromotionRules.Validate(input with { BranchIds = [] }));
        Assert.Throws<ArgumentException>(() => ShopigoPromotionRules.Validate(input with
        { Rule = new() { ProductDiscounts = [new("001",1,"001",1,"PERCENTAGE",101)] } }));
        Assert.False(ShopigoPromotionRules.Overlaps(input,input with { BranchIds = [12] }));
        Assert.False(ShopigoPromotionRules.Overlaps(input,input with { StartDate = input.EndDate }));
    }

    [SqlServerFact]
    public async Task LocalShopigo_CreatePublishConflictPauseArchiveGroupsAndReport()
    {
        await using var test = await TemporarySqlServerDatabase.CreateAsync();
        await using var connection = new SqlConnection(test.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE promotion_types(id int,code nvarchar(25));
            INSERT promotion_types VALUES(3,'PUF1'),(1,'PTI1'),(2,'PUI1'),(5,'PUI2'),(6,'PUI3');
            CREATE TABLE promotions(id int IDENTITY PRIMARY KEY, name nvarchar(200), start_date datetime2,
                end_date datetime2,is_active bit,deleted_at datetime2,updated_at datetime2 DEFAULT SYSDATETIME(),
                parameters nvarchar(max),promotion_type_id int);
            CREATE TABLE promotion_products(promotion_id int);
            CREATE TABLE promotion_customers(promotion_id int);
            CREATE TABLE promotion_payment_methods(promotion_id int);
            CREATE TABLE promotion_branches(id int IDENTITY,promotion_id int,branch_id int);
            CREATE TABLE branches(id int,name nvarchar(100),depo_id int,deleted_at datetime2);
            INSERT branches VALUES(11,'A',101,NULL),(12,'B',102,NULL);
            CREATE TABLE inventory(id int,inventory_code nvarchar(50),name nvarchar(100),is_promotable bit,deleted_at datetime2);
            INSERT inventory VALUES(1,'001','A',1,NULL),(2,'002','B',1,NULL);
            CREATE TABLE BarkodTanimlari(bar_stokkodu nvarchar(50),bar_kodu nvarchar(50));
            INSERT BarkodTanimlari VALUES('001','123456'),('001','123456');
            CREATE TABLE promosyon_yapilmayacak_urunler(inventory_code varchar(50));
            CREATE TABLE [Groups](id int IDENTITY, name nvarchar(100),type nvarchar(30),[groups] nvarchar(max),deleted_at datetime2,updated_at datetime2 DEFAULT SYSDATETIME());
            CREATE TABLE groups_data(id int IDENTITY, groups_id int,type nvarchar(30), code nvarchar(100),create_date datetime);
            CREATE TABLE received_sales(promotion_id int, subeno nvarchar(30),kasano nvarchar(30),initiated_by nvarchar(30),
                receipt_number nvarchar(50),uuid nvarchar(100),original_price float,total_price float,discount float,
                status nvarchar(10),deleted_at datetime2,received_at datetime2);
            INSERT received_sales VALUES(1,'101','1','2','123','a',120,100,20,'4',NULL,GETDATE());
            """;
        await cmd.ExecuteNonQueryAsync();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
            { ["ConnectionStrings:ShopigoCiroConnection"] = test.ConnectionString }).Build();
        var service = new ShopigoPromotionService(config,NullLogger<ShopigoPromotionService>.Instance);
        var ct = CancellationToken.None;
        var a = await service.SaveAsync(null,Input("PUF1"),ct);
        var b = await service.SaveAsync(null,Input("PUF1"),ct);
        Assert.False(a.Enabled);
        await service.ChangeStateAsync(a.Id,a.Campaign.Version!,"publish",ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ChangeStateAsync(b.Id,b.Campaign.Version!,"publish",ct));
        async Task<PromotionItem> Current() => (await service.CatalogAsync(ct)).Items.Single(x => x.Id == a.Id);
        Assert.Equal("Active",(await Current()).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ChangeStateAsync(a.Id,"old","pause",ct));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.ChangeStateAsync(a.Id,(await Current()).Campaign.Version!,"delete",ct));
        await service.ChangeStateAsync(a.Id,(await Current()).Campaign.Version!,"pause",ct);
        var edit = await service.SaveAsync(a.Id,(await Current()).Campaign with { Name = "Başka" },ct);
        await service.ChangeStateAsync(a.Id,edit.Campaign.Version!,"delete",ct);
        Assert.Equal("Deleted",(await Current()).Status);
        await service.BlockAsync(new("001",true),ct);
        Assert.True(Assert.Single(await service.ProductsAsync("123456",false,ct)).Blocked);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(null,Input("PUF1"),ct));
        await service.BlockAsync(new("001",false),ct);
        var gid = await service.SaveGroupAsync(null,new("product","Ürün",["001","001"],[]),ct);
        Assert.Single(await service.MembersAsync(gid,"product",null,0,ct));
        var group = Assert.Single((await service.CatalogAsync(ct)).Groups);
        await service.DeleteGroupAsync(gid,"product",group.Version,ct);
        Assert.Empty((await service.CatalogAsync(ct)).Groups);
        var customer = await service.SaveGroupAsync(null,new("customer","Üye",["C1"],[]),ct);
        var basket = Input("PTI1") with { Rule = new() { Groups = [customer], Value = 5 } };
        var discount = await service.SaveAsync(null,basket,ct);
        await service.ChangeStateAsync(discount.Id,discount.Campaign.Version!,"publish",ct);
        var memberGroup = Assert.Single((await service.CatalogAsync(ct)).Groups);
        var emptyGroup = new PromotionGroupChange("customer","Üye",[],["C1"],memberGroup.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveGroupAsync(customer,emptyGroup,ct));
        var live = (await service.CatalogAsync(ct)).Items.Single(item => item.Id == discount.Id);
        await service.ChangeStateAsync(live.Id,live.Campaign.Version!,"pause",ct);
        await service.SaveGroupAsync(customer,emptyGroup,ct);
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(null,basket,ct));
        var report = Assert.Single(await service.SalesAsync(DateTime.Today,DateTime.Today,101,null,null,null,null,ct));
        Assert.Equal(20m,report.Discount);
        Assert.Empty(await service.SalesAsync(DateTime.Today,DateTime.Today,102,null,null,null,null,ct));
    }
}
