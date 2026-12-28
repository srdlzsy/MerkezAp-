using System.Data;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.YeniKasaYonetimi;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.YeniKasaYonetimi.ShopigoPromotionRules;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.YeniKasaYonetimi;

public sealed partial class ShopigoPromotionService
{
    public async Task<List<PromotionMember>> MembersAsync(int id, string type, string? search, int offset, CancellationToken ct)
    {
        await using var db = Open();
        var query = search?.Trim() ?? "";
        if (offset < 0 || type is not ("product" or "customer")) throw new ArgumentException("Geçersiz grup.");
        return await db.Database.SqlQuery<PromotionMember>($"""
            SELECT d.id Id, d.code Code, ISNULL(i.name,N'') Name
            FROM dbo.groups_data d JOIN dbo.[Groups] g ON g.id=d.groups_id
            LEFT JOIN dbo.inventory i ON g.type='product' AND i.inventory_code=d.code
            WHERE d.groups_id={id} AND g.type={type} AND g.deleted_at IS NULL AND d.code IS NOT NULL
              AND ({query}=N'' OR CHARINDEX({query},d.code)>0 OR CHARINDEX({query},i.name)>0)
            ORDER BY d.id OFFSET {offset} ROWS FETCH NEXT 100 ROWS ONLY
            """).ToListAsync(ct);
    }

    private static async Task GuardGroup(ShopigoCiroDbContext db, int id, string type, string? version, CancellationToken ct)
    {
        var current = (await db.Database.SqlQuery<DateTime>($"""
            SELECT updated_at AS [Value] FROM dbo.[Groups]
            WHERE id={id} AND type={type} AND deleted_at IS NULL AND [groups]=N'[]'
            """).ToListAsync(ct)).SingleOrDefault();
        if (current == default || Version(current) != version)
            throw new InvalidOperationException("Grup değişmiş, silinmiş veya farklı bir biçim kullanıyor. Yenileyin.");
        var active = (await ReadAsync(db,ct)).FirstOrDefault(i => i.Status is "Active" or "Scheduled" &&
            (i.ReadOnlyReason != null || GroupIds(i.Campaign).Contains(id)));
        if (active != null)
            throw new InvalidOperationException($"Önce bağlı veya kuralı doğrulanamayan kampanyayı durdurun (#{active.Id}).");
    }

    public async Task<int> SaveGroupAsync(int? id, PromotionGroupChange change, CancellationToken ct)
    {
        if (change.Type is not ("customer" or "product") || string.IsNullOrWhiteSpace(change.Name) ||
            change.Name.Length > 200 || change.Add == null || change.Remove == null ||
            change.Add.Length + change.Remove.Length > 1000 ||
            change.Add.Concat(change.Remove).Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 50 || x != x.Trim()) ||
            change.Remove.Intersect(change.Add).Any() || (id == null && change.Add.Length == 0))
            throw new ArgumentException("Grup adı, türü ve en fazla 1000 üyelik kodu girin.");
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var name = change.Name.Trim();
        var type = change.Type;
        var dataType = type == "customer" ? "customer" : "inventory";
        if ((await db.Database.SqlQuery<int>($"""
            SELECT id AS [Value] FROM dbo.[Groups] WHERE type={type} AND name={name}
              AND deleted_at IS NULL AND id<>{id ?? 0}
            """).ToListAsync(ct)).Count != 0)
            throw new InvalidOperationException("Aynı isimli bir grup var.");

        if (type == "product") await CheckProducts(db,change.Add,ct);
        if (id == null)
        {
            id = (await db.Database.SqlQuery<int>($"""
                INSERT dbo.[Groups](name,type,[groups]) OUTPUT INSERTED.id AS [Value] VALUES({name},{type},N'[]')
                """).ToListAsync(ct)).Single();
        }
        else
        {
            await GuardGroup(db,id.Value,type,change.Version,ct);
            await db.Database.ExecuteSqlAsync($"UPDATE dbo.[Groups] SET name={name},updated_at=SYSDATETIME() WHERE id={id.Value}",ct);
        }

        var add = JsonSerializer.Serialize(change.Add);
        var remove = JsonSerializer.Serialize(change.Remove);
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM dbo.groups_data WHERE groups_id={id.Value} AND code IN (SELECT [value] FROM OPENJSON({remove}));
            INSERT dbo.groups_data(groups_id,type,code,create_date)
            SELECT DISTINCT {id.Value},{dataType},j.[value],GETDATE() FROM OPENJSON({add}) j
            WHERE NOT EXISTS(SELECT 1 FROM dbo.groups_data d WHERE d.groups_id={id.Value} AND d.code=j.[value]);
            """,ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("Shopigo grup {Id} güncellendi. Eklenen kod sayısı={Added} çıkarılan={Removed}",
            id, change.Add.Length, change.Remove.Length);
        return id.Value;
    }

    public async Task DeleteGroupAsync(int id, string type, string version, CancellationToken ct)
    {
        await using var db = Open();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await GuardGroup(db,id,type,version,ct);
        await db.Database.ExecuteSqlAsync($"UPDATE dbo.[Groups] SET deleted_at=SYSDATETIME(), updated_at=SYSDATETIME() WHERE id={id}",ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("Shopigo grup {Id} arşivlendi",id);
    }

    public async Task BlockAsync(PromotionBlockChange change, CancellationToken ct)
    {
        await using var db = Open();
        var code = change.Code?.Trim();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 50 || !code.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Stok kodu geçersiz.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var found = await db.Database.SqlQuery<int>($"SELECT id AS [Value] FROM dbo.inventory WHERE inventory_code={code} AND deleted_at IS NULL").ToListAsync(ct);
        if (found.Count != 1) throw new ArgumentException("Ürün bulunamadı.");
        if (change.Listed)
            await db.Database.ExecuteSqlAsync($"""
                IF NOT EXISTS (SELECT 1 FROM dbo.promosyon_yapilmayacak_urunler WHERE inventory_code={code})
                INSERT dbo.promosyon_yapilmayacak_urunler(inventory_code) VALUES({code});
                """,ct);
        else
            await db.Database.ExecuteSqlAsync($"DELETE FROM dbo.promosyon_yapilmayacak_urunler WHERE inventory_code={code}",ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("Shopigo hariç listesi {Code} durum={Listed}",code,change.Listed);
    }
}
