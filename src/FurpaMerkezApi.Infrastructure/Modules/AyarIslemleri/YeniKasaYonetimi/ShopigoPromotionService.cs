using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.YeniKasaYonetimi;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using static FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.YeniKasaYonetimi.ShopigoPromotionRules;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.YeniKasaYonetimi;

public sealed partial class ShopigoPromotionService(IConfiguration configuration, ILogger<ShopigoPromotionService> logger)
    : IShopigoPromotionService
{
    // Bir eklemenin sonucu belirsizse SQL komutlarını otomatik tekrarlamayın.
    private ShopigoCiroDbContext Open() => new(new DbContextOptionsBuilder<ShopigoCiroDbContext>()
        .UseSqlServer(configuration.GetConnectionString("ShopigoCiroConnection")
            ?? configuration.GetConnectionString("ShopigoConnection")
            ?? throw new InvalidOperationException("Shopigo bağlantısı tanımlı değil.")).Options);

    private sealed record Row(int Id, string Name, string Code, int TypeId, DateTime Starts, DateTime Ends,
        bool Enabled, DateTime Changed, DateTime? Deleted, string? Parameters, bool Restricted);
    private sealed record Scope(int CampaignId, int BranchId);
    private sealed record GroupRow(int Id, string Name, string Type, DateTime Changed, int Members);
    private static string Version(DateTime date) => date.Ticks.ToString(CultureInfo.InvariantCulture);

    private static async Task<List<PromotionItem>> ReadAsync(ShopigoCiroDbContext db, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT p.id Id, p.name Name, t.code Code, t.id TypeId, p.start_date Starts, p.end_date Ends,
                   p.is_active Enabled,p.updated_at Changed,p.deleted_at Deleted,p.parameters Parameters,
                   CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.promotion_products x WHERE x.promotion_id=p.id)
                     OR EXISTS (SELECT 1 FROM dbo.promotion_customers x WHERE x.promotion_id=p.id)
                     OR EXISTS (SELECT 1 FROM dbo.promotion_payment_methods x WHERE x.promotion_id=p.id)
                     THEN 1 ELSE 0 END AS bit) Restricted
            FROM dbo.promotions p JOIN dbo.promotion_types t ON t.id=p.promotion_type_id ORDER BY p.id DESC
            """).ToListAsync(ct);
        var scopes = (await db.Database.SqlQuery<Scope>($"""
            SELECT promotion_id CampaignId,branch_id BranchId FROM dbo.promotion_branches ORDER BY id
            """).ToListAsync(ct)).ToLookup(x => x.CampaignId, x => x.BranchId);
        var now = DateTime.Now;
        return rows.Select(row =>
        {
            var branches = scopes[row.Id].ToArray();
            var status = row.Deleted != null ? "Deleted" : row.Ends <= now ? "Expired" : !row.Enabled ? "Inactive" :
                row.Starts > now ? "Scheduled" : "Active";
            var input = new PromotionInput(row.Name, row.Code, row.Starts, row.Ends, branches.Length == 0,
                branches, new(), Version(row.Changed));
            string? reason = null;
            if (!Supported(row.Code)) reason = "Bu tip için doğrulanmış yazma şablonu yok.";
            else
            {
                try
                {
                    input = input with { Rule = Decode(row.Code, row.Parameters ?? "{}") };
                    Validate(input);
                    // Tanınmayan eski kuralları form kaydederken sessizce kaybetmeyin.
                    if (row.Restricted || !JsonNode.DeepEquals(JsonNode.Parse(row.Parameters!),
                            JsonNode.Parse(Encode(input, row.TypeId))))
                        reason = "Özel kısıt veya farklı kural biçimi var.";
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException
                    or FormatException or NullReferenceException or OverflowException)
                {
                    reason = "Kural okunamadı veya eksik.";
                    input = input with { Rule = new() };
                }
            }
            return new PromotionItem(row.Id, input, row.Enabled, status, reason);
        }).ToList();
    }

    private static Task<List<PromotionBranch>> Branches(ShopigoCiroDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<PromotionBranch>($"""
            SELECT id Id,depo_id WarehouseNo,name Name FROM dbo.branches
            WHERE deleted_at IS NULL AND depo_id>0 ORDER BY depo_id
            """).ToListAsync(ct);

    public async Task<PromotionCatalog> CatalogAsync(CancellationToken ct)
    {
        await using var db = Open();
        var items = await ReadAsync(db, ct);
        var groups = await db.Database.SqlQuery<GroupRow>($"""
            SELECT g.id Id,g.name Name,g.type [Type],g.updated_at Changed,ISNULL(d.n,0) Members
            FROM dbo.[Groups] g LEFT JOIN
            (SELECT groups_id,COUNT(*) n FROM dbo.groups_data GROUP BY groups_id) d ON d.groups_id=g.id
            WHERE g.deleted_at IS NULL ORDER BY g.name
            """).ToListAsync(ct);
        return new(items, await Branches(db, ct),
            groups.Select(g => new PromotionGroup(g.Id,g.Name,g.Type,g.Members,Version(g.Changed))).ToList());
    }

    public async Task<List<PromotionProduct>> ProductsAsync(string? search, bool blocked, CancellationToken ct)
    {
        await using var db = Open();
        var q = search?.Trim() ?? "";
        if (!blocked && q.Length < 2) return [];
        var take = blocked ? 5000 : 40;
        return await db.Database.SqlQuery<PromotionProduct>($"""
            SELECT TOP ({take}) i.inventory_code Code,i.name Name,
                CAST(IIF(i.is_promotable=0 OR b.inventory_code IS NOT NULL,1,0) AS bit) Blocked,
                CAST(IIF(b.inventory_code IS NOT NULL,1,0) AS bit) Listed,
                CAST(IIF(i.is_promotable=0,1,0) AS bit) InventoryBlocked
            FROM dbo.inventory i LEFT JOIN (SELECT DISTINCT inventory_code FROM dbo.promosyon_yapilmayacak_urunler) b
                ON b.inventory_code=i.inventory_code
            LEFT JOIN (
                SELECT DISTINCT bar_stokkodu FROM dbo.BarkodTanimlari
                WHERE {q}<>N'' AND bar_kodu={q} AND bar_stokkodu IS NOT NULL
            ) barcode ON barcode.bar_stokkodu=i.inventory_code
            WHERE i.deleted_at IS NULL AND ({blocked}=0 OR i.is_promotable=0 OR b.inventory_code IS NOT NULL)
              AND ({q}=N'' OR barcode.bar_stokkodu IS NOT NULL
                   OR CHARINDEX({q},i.name)>0 OR CHARINDEX({q},i.inventory_code)>0)
            ORDER BY CASE WHEN i.inventory_code={q} THEN 0 WHEN barcode.bar_stokkodu IS NOT NULL THEN 1 ELSE 2 END,
                     i.name, i.inventory_code
            OPTION (RECOMPILE)
            """).ToListAsync(ct);
    }

    private static PromotionItem Require(List<PromotionItem> items, int id, string? version)
    {
        var item = items.SingleOrDefault(r => r.Id == id && r.Status != "Deleted");
        if (item is null || item.Campaign.Version != version)
            throw new InvalidOperationException("Kampanya değişmiş veya silinmiş. Listeyi yenileyin.");
        if (item.ReadOnlyReason != null) throw new InvalidOperationException(item.ReadOnlyReason);
        return item;
    }

    private sealed record GroupCode(int GroupId, string Code);
    private static Task<List<GroupCode>> LoadProducts(ShopigoCiroDbContext db, IEnumerable<int> ids, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(ids.Distinct());
        return db.Database.SqlQuery<GroupCode>($"""
            SELECT d.groups_id GroupId,d.code Code FROM dbo.groups_data d
            JOIN dbo.[Groups] g ON g.id=d.groups_id AND g.deleted_at IS NULL AND g.type='product'
            WHERE d.groups_id IN (SELECT [value] FROM OPENJSON({json}) WITH ([value] int '$'))
              AND d.type='inventory' AND d.code IS NOT NULL
            """).ToListAsync(ct);
    }

    private static async Task<Dictionary<string,string>> CheckProducts(ShopigoCiroDbContext db,
        IEnumerable<string> codes, CancellationToken ct)
    {
        var unique = codes.Distinct().ToArray();
        if (unique.Length == 0) return [];
        var json = JsonSerializer.Serialize(unique);
        var products = await db.Database.SqlQuery<PromotionProduct>($"""
            SELECT i.inventory_code Code, i.name Name,CAST(0 AS bit) Blocked,
                   CAST(0 AS bit) Listed,CAST(0 AS bit) InventoryBlocked
            FROM dbo.inventory i
            WHERE i.inventory_code IN (SELECT [value] FROM OPENJSON({json}))
              AND i.deleted_at IS NULL AND i.is_promotable=1
              AND NOT EXISTS(SELECT 1 FROM dbo.promosyon_yapilmayacak_urunler e WHERE e.inventory_code=i.inventory_code)
            """).ToListAsync(ct);
        var lookup = products.ToDictionary(x => x.Code, x => x.Name);
        var missing = unique.Where(code => !lookup.ContainsKey(code)).Take(5).ToArray();
        if (missing.Length != 0)
            throw new ArgumentException($"Ürün bulunamadı veya indirime kapalı. {string.Join(", ",missing)}");
        return lookup;
    }

    private static async Task<PromotionInput> Check(ShopigoCiroDbContext db, List<PromotionItem> items,
        int? id, PromotionInput p, CancellationToken ct)
    {
        Validate(p);
        if (p.EndDate <= DateTime.Now) throw new ArgumentException("Bitiş zamanı geçmiş.");
        if (!p.AllBranches && p.BranchIds.Except((await Branches(db, ct)).Select(b => b.Id)).Any())
            throw new ArgumentException("Seçili şube bulunamadı.");

        var concurrent = items.Where(x => x.Id != id && x.Enabled && x.Status != "Deleted" &&
            Overlaps(x.Campaign, p)).ToList();
        if (concurrent.Any(x => x.ReadOnlyReason != null))
            throw new InvalidOperationException("Bu tarihlerde kuralı denetlenemeyen aktif kampanya var.");
        var ids = GroupIds(p);
        var others = concurrent.Select(x => x.Campaign).Where(x => x.Code != "PTI1").SelectMany(GroupIds);
        var members = await LoadProducts(db, others.Concat(p.Code == "PTI1" ? [] : ids), ct);
        if (p.Code == "PTI1")
        {
            var customerIds = await db.Database.SqlQuery<int>($"""
                SELECT g.id AS [Value] FROM dbo.[Groups] g
                WHERE g.type='customer' AND g.deleted_at IS NULL
                  AND EXISTS (SELECT 1 FROM dbo.groups_data d
                              WHERE d.groups_id=g.id AND d.type='customer' AND d.code IS NOT NULL AND d.code<>N'')
                """).ToListAsync(ct);
            if (ids.Except(customerIds).Any()) throw new ArgumentException("Müşteri grubu bulunamadı veya boş.");
        }
        else if (ids.Except(members.Select(x => x.GroupId)).Any())
            throw new ArgumentException("Ürün grubu boş, silinmiş veya bulunamadı.");

        HashSet<string> Products(PromotionInput input)
        {
            var selected = GroupIds(input).ToHashSet();
            return Codes(input).Concat(members.Where(x => selected.Contains(x.GroupId)).Select(x => x.Code)).ToHashSet();
        }

        var selectedCodes = Products(p);
        var names = await CheckProducts(db, selectedCodes, ct);
        foreach (var other in concurrent)
        {
            var conflict = p.Code == "PTI1"
                ? other.Campaign.Code == "PTI1" && GroupIds(other.Campaign).Intersect(ids).Any()
                : other.Campaign.Code != "PTI1" && selectedCodes.Overlaps(Products(other.Campaign));
            if (conflict)
                throw new InvalidOperationException($"Aynı tarih ve kapsamda çakışan kampanya: {other.Campaign.Name} (#{other.Id}).");
        }

        var rule = p.Rule;
        if (p.Code == "PUF1")
            rule = rule with { ProductDiscounts = rule.ProductDiscounts.Select(row => row with
            {
                RequiredInventoryName = names[row.RequiredInventoryCode],
                DiscountedInventoryName = names[row.DiscountedInventoryCode]
            }).ToArray() };
        if (p.Code == "PUI2") rule = rule with { DiscountedInventoryName = names[rule.DiscountedProductCode!] };
        return p with { Name = p.Name.Trim(), Rule = rule };
    }

    public async Task<PromotionItem> SaveAsync(int? id, PromotionInput input, CancellationToken ct)
    {
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var items = await ReadAsync(db, ct);
        if (id.HasValue)
        {
            var old = Require(items, id.Value, input.Version);
            if (old.Enabled && old.Status != "Expired")
                throw new InvalidOperationException("Düzenlemeden önce kampanyayı durdurun.");
            if (old.Campaign.Code != input.Code) throw new ArgumentException("Kampanya tipi değiştirilemez.");
        }
        var p = await Check(db, items, id, input, ct);
        var type = (await db.Database.SqlQuery<int>($"SELECT id AS [Value] FROM dbo.promotion_types WHERE code={p.Code}")
            .ToListAsync(ct)).Single();
        var json = Encode(p, type);
        if (id is null)
        {
            id = (await db.Database.SqlQuery<int>($"""
                INSERT dbo.promotions(name,start_date,end_date,is_active,promotion_type_id,parameters)
                OUTPUT INSERTED.id AS [Value] VALUES({p.Name},{p.StartDate},{p.EndDate},0,{type},{json})
                """).ToListAsync(ct)).Single();
        }
        else
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE dbo.promotions SET name={p.Name},start_date={p.StartDate},end_date={p.EndDate},
                is_active=0,parameters={json},updated_at=SYSDATETIME() WHERE id={id.Value};
                DELETE FROM dbo.promotion_branches WHERE promotion_id={id.Value};
                """,ct);
        }
        var branches = JsonSerializer.Serialize(p.BranchIds);
        await db.Database.ExecuteSqlAsync($"""
            INSERT dbo.promotion_branches(promotion_id,branch_id)
            SELECT {id.Value},CONVERT(int,[value]) FROM OPENJSON({branches})
            """,ct);
        var saved = RequireSaved(await ReadAsync(db,ct),id.Value);
        await tx.CommitAsync(ct);
        logger.LogInformation("Shopigo kampanya {Id} pasif kaydedildi. Tip={Type}",id,type);
        return saved;
    }

    private static PromotionItem RequireSaved(List<PromotionItem> items, int id)
    {
        var saved = items.Single(i => i.Id == id);
        if (saved.ReadOnlyReason != null)
            throw new InvalidOperationException("Kaydedilen kural doğrulanamadı. İşlem geri alındı.");
        return saved;
    }

    public async Task ChangeStateAsync(int id, string version, string action, CancellationToken ct)
    {
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var items = await ReadAsync(db,ct);
        var old = Require(items,id,version);
        switch (action)
        {
            case "publish":
                if (old.Enabled) throw new InvalidOperationException("Kampanya zaten açık.");
                await Check(db,items,id,old.Campaign,ct);
                await db.Database.ExecuteSqlAsync($"UPDATE dbo.promotions SET is_active=1,updated_at=SYSDATETIME() WHERE id={id}",ct);
                break;
            case "pause":
                await db.Database.ExecuteSqlAsync($"UPDATE dbo.promotions SET is_active=0,updated_at=SYSDATETIME() WHERE id={id}",ct);
                break;
            case "delete":
                if (old.Enabled && old.Status != "Expired") throw new InvalidOperationException("Önce kampanyayı durdurun.");
                await db.Database.ExecuteSqlAsync($"UPDATE dbo.promotions SET is_active=0,deleted_at=SYSDATETIME(),updated_at=SYSDATETIME() WHERE id={id}",ct);
                break;
            default: throw new ArgumentException("Geçersiz işlem.");
        }
        await tx.CommitAsync(ct);
        logger.LogInformation("Shopigo kampanya {Id} işlemi {Action}",id,action);
    }

    public async Task<List<PromotionSales>> SalesAsync(DateTime from, DateTime to, int? warehouseNo,
        string? register, string? cashier, string? receipt, int? promotionId, CancellationToken ct)
    {
        if (from == default || to.Date < from.Date || to.Date == DateTime.MaxValue.Date || warehouseNo <= 0)
            throw new ArgumentException("Tarih veya depo geçersiz.");
        var start = from.Date;
        var end = to.Date.AddDays(1);
        var warehouse = warehouseNo?.ToString(CultureInfo.InvariantCulture);
        await using var db = Open();
        return await db.Database.SqlQuery<PromotionSales>($"""
            SELECT s.promotion_id PromotionId,COALESCE(p.name,N'Silinmiş kampanya') Name,
              COALESCE(t.code,N'') Code,COALESCE(TRY_CONVERT(int,s.subeno),0) WarehouseNo,
              COUNT(*) ReceiptCount,
              SUM(CONVERT(decimal(19,2),COALESCE(s.original_price,s.total_price+ISNULL(s.discount,0),0))) Gross,
              SUM(CONVERT(decimal(19,2),ISNULL(s.discount,0))) Discount,
              SUM(CONVERT(decimal(19,2),ISNULL(s.total_price,0))) Net,
              CONVERT(decimal(19,2),AVG(CONVERT(decimal(19,2),ISNULL(s.total_price,0)))) AverageBasket
            FROM dbo.received_sales s LEFT JOIN dbo.promotions p ON p.id=s.promotion_id
            LEFT JOIN dbo.promotion_types t ON t.id=p.promotion_type_id
            WHERE s.status='4' AND s.deleted_at IS NULL AND s.promotion_id>0
              AND s.received_at>={start} AND s.received_at<{end}
              AND ({warehouse} IS NULL OR s.subeno={warehouse})
              AND ({register} IS NULL OR s.kasano={register})
              AND ({cashier} IS NULL OR s.initiated_by={cashier})
              AND ({receipt} IS NULL OR s.receipt_number={receipt} OR s.uuid={receipt})
              AND ({promotionId} IS NULL OR s.promotion_id={promotionId})
            GROUP BY s.promotion_id,p.name,t.code,s.subeno ORDER BY Discount DESC
            """).ToListAsync(ct);
    }
}
