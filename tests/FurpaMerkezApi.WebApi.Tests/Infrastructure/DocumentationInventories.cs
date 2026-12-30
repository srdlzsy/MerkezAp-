using System.Text;
using System.Text.RegularExpressions;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Infrastructure;

internal static class DocumentationInventories
{
    public static string Modules(string root, ApiDescription[] descriptions, int schemas)
    {
        var web = Path.Combine(root, "src", "FurpaMerkezApi.WebApi");
        var files = Directory.EnumerateFiles(Path.Combine(web, "Controllers"), "*.cs", SearchOption.AllDirectories)
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), @"\bclass\s+(\w+Controller)\b")
                .Select(m => (Name: m.Groups[1].Value, Path: Path.GetRelativePath(root, path).Replace('\\', '/'))))
            .GroupBy(x => x.Name)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Path.Length).ThenBy(x => x.Path, StringComparer.Ordinal).First().Path);
        var rows = descriptions.Select(api => new
        {
            Route = "/" + api.RelativePath!.Split('?')[0],
            Controller = (api.ActionDescriptor as ControllerActionDescriptor)?.ControllerTypeInfo.Name ?? "Program"
        }).ToArray();
        var text = new StringBuilder("<!-- BEGIN AUTO-GENERATED MODULES -->\n");
        text.AppendLine("## Koddan üretilen rota dizini\n");
        text.AppendLine($"{rows.Length} HTTP işlemi, {rows.Select(r => r.Route).Distinct().Count()} yol ve {schemas} JSON şeması. " +
            "Aynı yolun GET ve POST işlemleri ayrı sayılır. Alternatif yollar dahildir. Sağlık kontrolleri ayrıca Program.cs içinde tanımlıdır.\n");
        text.AppendLine("Her satırda aynı kök altındaki bir controller için bir örnek yol bulunur. Tüm yöntem ve yetkiler için [sözleşmede](API_SOZLESME_REFERANSI.md) yolu arayın.\n");
        text.AppendLine("| Rota kökü | Kod | İşlem | Örnek yol |");
        text.AppendLine("|---|---|---:|---|");
        foreach (var group in rows.GroupBy(x => (Root: x.Route.Split('/').ElementAtOrDefault(2) ?? "/", x.Controller))
                     .OrderBy(g => g.Key.Root, StringComparer.Ordinal).ThenBy(g => g.Key.Controller, StringComparer.Ordinal))
        {
            var (key, controller) = group.Key;
            var file = controller == "Program" ? "src/FurpaMerkezApi.WebApi/Program.cs" : files[controller];
            var route = group.Select(x => x.Route).OrderBy(r => r.Length).ThenBy(r => r, StringComparer.Ordinal).First();
            text.AppendLine($"| `{key}` | [{controller}](../{file}) | {group.Count()} | `{route}` |");
        }
        return text.AppendLine("<!-- END AUTO-GENERATED MODULES -->").ToString();
    }

    public static string Indexes(string root)
    {
        var text = new StringBuilder("<!-- BEGIN AUTO-GENERATED INDEXES -->\n");
        text.AppendLine("## SQL dosyalarındaki indeksler\n");
        text.AppendLine("Bağlantı doğrudan tanıma gider. Tekrarlanan kurulum ve yükseltme blokları aynı satırda gösterilir. Filtre ve INCLUDE ayrıntılarını bağlantıdan kontrol edin.\n");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal))
        {
            var sql = File.ReadAllText(file);
            var name = Path.GetFileName(file);
            // Only parse the DDL conventions used by our scripts. New syntax must not disappear silently.
            var matches = Regex.Matches(sql, @"(?i)\bCREATE\s+(UNIQUE\s+)?(?:NONCLUSTERED\s+)?INDEX\s+(\w+)\s+ON\s+dbo\.(\w+)\s*\(([^)]+)\)");
            Assert.Equal(Regex.Matches(sql, @"(?im)^\s*(?:EXEC\s*\(N')?CREATE\s+(?:UNIQUE\s+)?(?:NONCLUSTERED\s+)?INDEX\b").Count, matches.Count);
            if (matches.Count == 0) continue;
            var indexes = matches.GroupBy(m => (
                Database: Regex.Match(sql[..m.Index], @"(?im)^USE\s+\[(\w+)\]", RegexOptions.RightToLeft).Groups[1].Value,
                Table: m.Groups[3].Value, Name: m.Groups[2].Value)).ToArray();
            text.AppendLine($"### [{name}]({name}) · {indexes.Length} indeks\n");
            text.AppendLine("| Veritabanı / tablo | İndeks | Sıralı anahtar | Benzersiz | SQL satırı |");
            text.AppendLine("|---|---|---|---|---|");
            foreach (var group in indexes)
            {
                var (database, table, index) = group.Key;
                if (database == "")
                {
                    Assert.Contains("DB_NAME() <> N'Furpa'", sql);
                    database = "Furpa";
                }
                var keys = Regex.Replace(group.Last().Groups[4].Value.Trim(), @"\s*,\s*", ", ");
                var unique = group.Last().Groups[1].Success ? "Evet" : "Hayır";
                var links = group.Select(m => sql[..m.Index].Count(c => c == '\n') + 1).Select(line => $"[{line}]({name}#L{line})");
                text.AppendLine($"| `{database}.{table}` | `{index}` | `{keys}` | {unique} | {string.Join(", ", links)} |");
            }
            text.AppendLine();
        }

        // Build SQL Server metadata without opening a connection or running any migrations.
        using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer().Options);
        var indexesInModel = db.Model.GetRelationalModel().Tables.SelectMany(t => t.Indexes)
            .OrderBy(i => i.Table.Name, StringComparer.Ordinal).ThenBy(i => i.Name, StringComparer.Ordinal).ToArray();
        text.AppendLine($"## AuthDbContext modelindeki {indexesInModel.Length} indeks\n");
        text.AppendLine("EF modelinin hedefidir. Birincil anahtarlar ve canlıdaki ek indeksler dahil değildir. İki listede geçen e-irsaliye indekslerini iki kez saymayın.\n");
        text.AppendLine("| Tablo | İndeks | Sıralı anahtar | Benzersiz |");
        text.AppendLine("|---|---|---|---|");
        foreach (var index in indexesInModel)
        {
            var keys = string.Join(", ", index.Columns.Select(c => c.Name));
            text.AppendLine($"| `{index.Table.Name}` | `{index.Name}` | `{keys}` | {(index.IsUnique ? "Evet" : "Hayır")} |");
        }
        return text.AppendLine("<!-- END AUTO-GENERATED INDEXES -->").ToString();
    }
}
