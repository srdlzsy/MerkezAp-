using System.Globalization;
using System.Text;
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
        var firstGroup = expanded.IndexOf('[', StringComparison.Ordinal);
        if (expanded.StartsWith("Trendyol Go batch basarisiz.", StringComparison.Ordinal) && firstGroup >= 0)
        {
            expanded = expanded[firstGroup..];
        }

        var parts = expanded.StartsWith('[')
            ? EncodedGroupSeparatorRegex().Split(expanded).SelectMany(part => part.StartsWith('[')
                ? new[] { part }
                : part.Split(['|', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            : expanded.Split(['|', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts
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
                    AffectedItemCount = group.Sum(item => item.AffectedItemCount),
                    RawMessages = group.SelectMany(item => item.RawMessages ?? [])
                        .Distinct(StringComparer.Ordinal).ToArray(),
                    CountIsExact = group.All(item => item.CountIsExact)
                };
            })
            .Take(12)
            .ToArray();
    }

    internal static IReadOnlyCollection<TrendyolGoWorkflowIssueDto> ClassifyRows(
        IEnumerable<IReadOnlyCollection<string>> rows) =>
        rows.SelectMany(reasons => (reasons.Count == 0 ? new[] { string.Empty } : reasons)
                .Select(ClassifyOne)
                .GroupBy(issue => issue.Code, StringComparer.Ordinal)
                .Select(group => group.First() with
                {
                    AffectedItemCount = 1,
                    RawMessages = group.Select(issue => issue.RawMessage!)
                        .Where(message => !string.IsNullOrWhiteSpace(message))
                        .Distinct(StringComparer.Ordinal).ToArray()
                }))
            .GroupBy(issue => issue.Code, StringComparer.Ordinal)
            .Select(group => group.First() with
            {
                AffectedItemCount = group.Count(),
                RawMessages = group.SelectMany(issue => issue.RawMessages!)
                    .Distinct(StringComparer.Ordinal).ToArray(),
                CountIsExact = true
            }).ToArray();

    internal static TrendyolGoWorkflowIssueDto ClassifyOne(string value)
    {
        var encoded = EncodedGroupRegex().Match(value);
        if (encoded.Success && int.TryParse(encoded.Groups[2].Value, out var encodedCount))
        {
            var code = encoded.Groups[1].Value;
            var definition = ClassifyOne(code switch
            {
                "DUPLICATE_REQUEST_WINDOW" => "same request",
                _ => code
            });
            return definition with
            {
                Cause = value.Trim(),
                AffectedItemCount = encodedCount,
                RawMessage = encoded.Groups[3].Value.Length > 0 ? encoded.Groups[3].Value : null,
                RawMessages = encoded.Groups[3].Value.Length > 0 ? [encoded.Groups[3].Value] : [],
                CountIsExact = true
            };
        }

        var countMatch = CountRegex().Match(value);
        var count = countMatch.Success && int.TryParse(countMatch.Groups[1].Value, out var parsedCount)
            ? parsedCount
            : 1;
        var normalized = Normalize(value);

        if ((ContainsAny(normalized, "gunluk", "daily", "gun icerisinde", "ayni gun", "bugun", "gun icinde") &&
                ContainsAny(normalized, "stok", "stog", "stock") &&
                ContainsAny(normalized, "kilit", "lock", "guncelleneme", "guncelleme yapilamaz", "guncelleme yapamaz", "degistirileme", "cannot", "can not")) ||
            ContainsAny(normalized, "daily_stock_lock"))
        {
            return Issue("DAILY_STOCK_LOCK", "Günlük stok kilidi", value,
                "Picker veya panel üzerinden gün içinde güncellenen ürünün stoğu gün sonuna kadar entegrasyondan güncellenemiyor.",
                "Gerçek stoğu ve panel/picker güncellemesini kontrol edin; gün sonundaki kilit bitince yeniden değerlendirin.", count);
        }

        if (ContainsAny(normalized, "stok kapali", "stogu kapali", "stoga kapali", "stok guncellemesine kapali",
            "stok guncellemeye kapali", "stok guncellemesi kapali", "stok guncelleme islemine kapali",
            "stock closed", "stock_closed", "stock update is closed", "stock updates are disabled") ||
            (ContainsAny(normalized, "stok problemi", "stock problem") && ContainsAny(normalized, "kapat", "closed")))
        {
            return Issue("STOCK_CLOSED", "Stok sorunu nedeniyle kapalı", value,
                "Ürün stok sorunu nedeniyle satışa kapatılmış; ilgili güncelleme kabul edilmedi.",
                "Fiziksel stoğu doğrulayın ve Mikro/Trendyol stoklarını gerçek stokla uzlaştırın. Gerçek stok artışı varsa doğru miktarı gönderin; ürünü açmak için yapay stok artışı yapmayın.", count);
        }

        if (ContainsAny(normalized, "connection", "connect to", "timeout", "timed out", "baglanti",
            "unreachable", "name resolution", "socket", "service unavailable", "gateway", "connection_error"))
        {
            return Issue("CONNECTION_ERROR", "Bağlantı hatası", value,
                "Trendyol işlem sonucu bağlantı nedeniyle doğrulanamadı.",
                "Trendyol servis erişimini ve ağ bağlantısını kontrol edin.", count);
        }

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

        if (ContainsAny(normalized, "urun bulunamad", "product not found", "catalog not found", "katalogda yok",
                "catalog_product_not_found") ||
            (ContainsAny(normalized, "product", "catalog", "katalog", "urun", "barkod", "barcode") &&
                ContainsAny(normalized, "not found", "not_found", "notfound", "missing", "bulunamad", "mevcut degil")))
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
        new(code, title, cause.Trim(), impact, action, Math.Max(1, count),
            cause, [cause]);

    private static string Normalize(string value) =>
        new string(value.ToLowerInvariant().Replace('\u0131', 'i')
            .Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .ToArray());

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\((\d+)\s*(?:urun|ürün|kayit|kayıt)\)", RegexOptions.IgnoreCase)]
    private static partial Regex CountRegex();

    [GeneratedRegex(@"^\[(DAILY_STOCK_LOCK|STOCK_CLOSED|CONNECTION_ERROR|CATALOG_PRODUCT_NOT_FOUND|BARCODE_MISMATCH|BRAND_MAPPING_REQUIRED|CATEGORY_MAPPING_REQUIRED|DUPLICATE_REQUEST_WINDOW|PRICE_VALIDATION_FAILED|UPSTREAM_REJECTED)\]\s+.*?\((\d+)\s+urun\):\s?(.*)$", RegexOptions.Singleline)]
    private static partial Regex EncodedGroupRegex();

    [GeneratedRegex(@"\s+\|\s+(?=\[[A-Z_]+\]|Otomatik katalog:)")]
    private static partial Regex EncodedGroupSeparatorRegex();
}

