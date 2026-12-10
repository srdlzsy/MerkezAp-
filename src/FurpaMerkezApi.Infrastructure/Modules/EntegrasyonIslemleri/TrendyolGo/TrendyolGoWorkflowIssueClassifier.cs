using System.Text.RegularExpressions;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal static partial class TrendyolGoWorkflowIssueClassifier
{
    public static IReadOnlyCollection<TrendyolGoWorkflowIssueDto> Classify(string? error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return [];
        }

        var expanded = error.Replace(
            "marka ve kategori eslemesi gerekli",
            "marka eslemesi gerekli; kategori eslemesi gerekli",
            StringComparison.OrdinalIgnoreCase);

        return expanded
            .Split(['|', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ClassifyOne)
            .GroupBy(item => item.Code, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var first = group.First();
                var causes = string.Join(
                    " | ",
                    group.Select(item => item.Cause)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Take(3));
                return first with
                {
                    Cause = causes,
                    AffectedItemCount = group.Sum(item => item.AffectedItemCount)
                };
            })
            .Take(12)
            .ToArray();
    }

    private static TrendyolGoWorkflowIssueDto ClassifyOne(string value)
    {
        var countMatch = CountRegex().Match(value);
        var count = countMatch.Success && int.TryParse(countMatch.Groups[1].Value, out var parsedCount)
            ? parsedCount
            : 1;
        var normalized = value.ToLowerInvariant();

        if (ContainsAny(normalized, "marka eslemesi gerekli", "brand", "marka bilgisi"))
        {
            return Issue(
                "BRAND_MAPPING_REQUIRED",
                "Marka eşlemesi eksik",
                value,
                "Ürün Trendyol kataloğunda otomatik açılamadı; diğer ürünlerin gönderimi devam etti.",
                "Yönetim > Marka Eşlemeleri bölümünde Mikro marka kodunu Trendyol markasıyla eşleştirin.",
                count);
        }

        if (ContainsAny(normalized, "kategori eslemesi gerekli", "category", "kategori bilgisi", "leaf"))
        {
            return Issue(
                "CATEGORY_MAPPING_REQUIRED",
                "Kategori eşlemesi eksik",
                value,
                "Ürün Trendyol kataloğunda otomatik açılamadı; diğer ürünlerin gönderimi devam etti.",
                "Yönetim > Mikro Kategori Kuralları bölümünden seçilebilir son Trendyol kategorisini eşleştirin.",
                count);
        }

        if (ContainsAny(normalized, "urun bulunamad", "ürün bulunamad", "product not found", "catalog not found", "katalogda yok"))
        {
            return Issue(
                "CATALOG_PRODUCT_NOT_FOUND",
                "Ürün Trendyol mağaza kataloğunda yok",
                value,
                "Bu ürünün fiyatı veya stoğu güncellenemedi; paketteki diğer ürünler işlendi.",
                "Sistem önce kayıtlı barkod eşlemesini, sonra stok koduna bağlı alternatif barkodu dener; eşleme yoksa marka ve kategori tanımlarını tamamlayın.",
                count);
        }

        if (ContainsAny(normalized, "barkod", "barcode"))
        {
            return Issue(
                "BARCODE_MISMATCH",
                "Barkod eşleşmedi",
                value,
                "Mikro barkodu Trendyol mağazasındaki ürünle eşleşmediği için ilgili ürün güncellenemedi.",
                "Mikro stok kodu ve birimi doğruysa sistem alternatif barkodu öğrenir; birden fazla aday varsa ürün kartındaki barkodları düzeltin.",
                count);
        }

        if (ContainsAny(normalized, "15 dakika", "15 minutes", "same request", "ayni iste"))
        {
            return Issue(
                "DUPLICATE_REQUEST_WINDOW",
                "Aynı gönderim kısa sürede tekrarlandı",
                value,
                "Trendyol tekrarlı paketi kabul etmedi; mevcut önceki paket etkilenmez.",
                "15 dakikalık pencerenin bitmesini bekleyin. Yeniden göndermek zorunlu değildir.",
                count);
        }

        if (ContainsAny(normalized, "fiyat", "price"))
        {
            return Issue(
                "PRICE_VALIDATION_FAILED",
                "Fiyat kuralı reddedildi",
                value,
                "İlgili ürünün fiyatı güncellenmedi; stok veya diğer ürünler işlenmiş olabilir.",
                "Paket detayındaki ürünün Mikro satış fiyatını ve Trendyol fiyat sınırlarını kontrol edin.",
                count);
        }

        return Issue(
            "UPSTREAM_REJECTED",
            "Trendyol isteği reddetti",
            value,
            "Yalnız hatalı satırlar güncellenmedi; başarılı satırlar korunur.",
            "Paket detayını açın. Mesaj iş kuralı belirtmiyorsa işlem numarasıyla Trendyol entegrasyon yanıtını kontrol edin.",
            count);
    }

    private static TrendyolGoWorkflowIssueDto Issue(
        string code,
        string title,
        string cause,
        string impact,
        string action,
        int count) =>
        new(code, title, cause.Trim(), impact, action, Math.Max(1, count));

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\((\d+)\s*(?:urun|ürün|kayit|kayıt)\)", RegexOptions.IgnoreCase)]
    private static partial Regex CountRegex();
}

