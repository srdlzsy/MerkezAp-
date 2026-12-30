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

        var isBatchResponse = error.StartsWith("Trendyol Go batch basarisiz.", StringComparison.OrdinalIgnoreCase);
        var expanded = error.Replace(
            "marka ve kategori eslemesi gerekli",
            "marka eslemesi gerekli; kategori eslemesi gerekli",
            StringComparison.OrdinalIgnoreCase);
        var firstGroup = expanded.IndexOf('[', StringComparison.Ordinal);
        if (isBatchResponse && firstGroup >= 0)
        {
            expanded = expanded[firstGroup..];
        }
        else if (isBatchResponse)
        {
            expanded = SummaryPrefixRegex().Replace(expanded, string.Empty);
        }

        var parts = expanded.StartsWith('[')
            ? EncodedGroupSeparatorRegex().Split(expanded).SelectMany(part => part.StartsWith('[')
                ? new[] { part }
                : part.Split(['|', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            : expanded.Split(['|', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts
            .Select(part =>
            {
                var issue = ClassifyOne(part);
                if (issue.Code == "UPSTREAM_REJECTED" && !isBatchResponse && !part.StartsWith('['))
                    return Issue("RESULT_UNCONFIRMED", "Paket sonucu doğrulanamadı", part,
                        "İşlemin hangi aşamada kaldığı bilinmiyor.",
                        "Paketi yeniden göndermeden önce işlem numarasıyla sonucunu kontrol edin.", 1);
                return issue;
            })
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
                    CountIsExact = group.All(item => item.CountIsExact),
                    ProductHint = group.Select(item => item.ProductHint).FirstOrDefault(hint => hint != null)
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
            var sample = encoded.Groups[3].Value;
            var barcode = sample.StartsWith("Barkod=", StringComparison.Ordinal) && sample.Length is > 7 and <= 39
                ? sample[7..] : null;
            return definition with
            {
                Cause = value.Trim(),
                ProductHint = barcode,
                AffectedItemCount = encodedCount,
                RawMessage = barcode is null && sample.Length > 0 ? sample : null,
                RawMessages = barcode is null && sample.Length > 0 ? [sample] : [],
                CountIsExact = true
            };
        }

        var countMatch = CountRegex().Match(value);
        var count = countMatch.Success && int.TryParse(countMatch.Groups[1].Value, out var parsedCount)
            ? parsedCount
            : 1;
        var normalized = Normalize(value);

        if (ContainsAny(normalized, "listing bulunamadi", "listing_missing"))
            return Issue("LISTING_MISSING", "Mağazada satış kaydı bulunamadı", value,
                "Satışa kapatma sonucu doğrulanmalı.", "Barkod ve stok koduyla güncel satış durumunu kontrol edin.", count);
        if (ContainsAny(normalized, "ayni stok koda sahip", "ayni stok koduna sahip", "stock_code_exists"))
            return Issue("STOCK_CODE_EXISTS", "Stok kodu katalogda mevcut", value,
                "Yeni ürün oluşturulmadı.", "Katalogdaki barkodu doğrulayın. Ürünü tekrar oluşturmayın.", count);

        if (ContainsAny(normalized, "dogrulanamadi", "sonuc alinamadi", "result_unconfirmed", "paket sonucu gonderilen barkodlarla uyusmuyor"))
        {
            return Issue("RESULT_UNCONFIRMED", "Sonuç doğrulanamadı", value,
                "Trendyol paketinin son durumu bilinmiyor.",
                "Tekrar göndermeden önce paket detayını yenileyin ve mağazadaki sonucu kontrol edin.", count);
        }

        if (ContainsAny(normalized, "mikro stok kart", "mikro fiyati bulunamadi",
            "depo eslemesi", "magaza eslemesi", "local_validation"))
        {
            return Issue("LOCAL_VALIDATION", "Furpa ürün veya mağaza bilgisi eksik", value,
                "Gönderim için gerekli yerel bilgiler doğrulanamadı.",
                "Depo ve mağaza eşlemesini, Mikro stok kartını ve satış fiyatını kontrol edin.", count);
        }

        if ((ContainsAny(normalized, "gunluk", "daily", "gun icerisinde", "ayni gun", "bugun", "gun icinde") &&
                ContainsAny(normalized, "stok", "stog", "stock") &&
                ContainsAny(normalized, "kilit", "lock", "guncelleneme", "guncelleme yapilamaz", "guncelleme yapamaz", "degistirileme", "cannot", "can not")) ||
            ContainsAny(normalized, "daily_stock_lock"))
        {
            return Issue("DAILY_STOCK_LOCK", "Günlük stok kilidi", value,
                "Picker veya panel üzerinden gün içinde güncellenen ürünün stoğu gün sonuna kadar entegrasyondan güncellenemiyor.",
                "Bugün aynı stoğu tekrar göndermeyin. Kilit kalkınca güncel stoğu kontrol edin.", count);
        }

        if (ContainsAny(normalized, "stok kapali", "stogu kapali", "stoga kapali", "stok guncellemesine kapali",
            "stok guncellemeye kapali", "stok guncellemesi kapali", "stok guncelleme islemine kapali",
            "stock closed", "stock_closed", "stock update is closed", "stock updates are disabled") ||
            (ContainsAny(normalized, "stok problemi", "stock problem") && ContainsAny(normalized, "kapat", "closed")))
        {
            return Issue("STOCK_CLOSED", "Stok sorunu nedeniyle kapalı", value,
                "Trendyol ürünü stok sorunu nedeniyle satışa kapattı.",
                "Fiziksel stoğu doğrulayın ve Mikro ile karşılaştırın. Ürünü açmak için yapay stok artışı yapmayın.", count);
        }

        if (ContainsAny(normalized, "connection", "connect to", "timeout", "timed out", "baglanti",
            "unreachable", "name resolution", "socket", "service unavailable", "gateway", "connection_error"))
        {
            return Issue("CONNECTION_ERROR", "Bağlantı hatası", value,
                "Trendyol işlem sonucu bağlantı nedeniyle doğrulanamadı.",
                "Ağ bağlantısını kontrol edin. Paketi yeniden göndermeden önce sonucu yenileyin.", count);
        }

        if (ContainsAny(normalized, "marka eslemesi gerekli", "brand", "marka bilgisi"))
        {
            return Issue(
                "BRAND_MAPPING_REQUIRED",
                "Marka eşlemesi eksik",
                value,
                "Ürün otomatik olarak kataloğa eklenemedi.",
                "Yönetim → Marka Eşlemeleri ekranında Mikro markasını Trendyol markasıyla eşleştirin.",
                count);
        }

        if (ContainsAny(normalized, "kategori eslemesi gerekli", "category", "kategori bilgisi", "leaf"))
        {
            return Issue(
                "CATEGORY_MAPPING_REQUIRED",
                "Kategori eşlemesi eksik",
                value,
                "Ürün otomatik olarak kataloğa eklenemedi.",
                "Yönetim → Mikro Kategori Kuralları ekranında son seviyedeki Trendyol kategorisini seçin.",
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
                "Bu barkod için mağazada güncellenecek ürün bulunamadı.",
                "Mağazada barkodu arayın. Eksikse marka ve kategori eşlemelerini kontrol edip katalog sonucunu yenileyin.",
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
            "Trendyol bu işlem için ayrıntılı bir hata sınıfı bildirmedi.",
            "Paket detayındaki hatalı satırları inceleyin. Neden görünmüyorsa paket numarasıyla destek isteyin.",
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
            cause, [cause], ProductHint: ProductHintRegex().Match(cause) is { Success: true } match
                ? match.Value : null);

    [GeneratedRegex(@"(?:FURPA)?\d{6,20}\s*\([^)\r\n]{1,100}\)", RegexOptions.IgnoreCase)]
    private static partial Regex ProductHintRegex();

    [GeneratedRegex(@"^Trendyol Go batch basarisiz\.\s*(?:(?:Basarili|Hatali|Bekleyen)\s*=\s*\d+[,\.]?\s*)+")]
    private static partial Regex SummaryPrefixRegex();

    private static string Normalize(string value) =>
        new string(value.ToLowerInvariant().Replace('\u0131', 'i')
            .Normalize(NormalizationForm.FormD)
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .ToArray());

    private static bool ContainsAny(string value, params string[] terms) =>
        terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\((\d+)\s*(?:urun|ürün|kayit|kayıt)\)", RegexOptions.IgnoreCase)]
    private static partial Regex CountRegex();

    [GeneratedRegex(@"^\[(DAILY_STOCK_LOCK|STOCK_CLOSED|CONNECTION_ERROR|CATALOG_PRODUCT_NOT_FOUND|BARCODE_MISMATCH|BRAND_MAPPING_REQUIRED|CATEGORY_MAPPING_REQUIRED|DUPLICATE_REQUEST_WINDOW|PRICE_VALIDATION_FAILED|UPSTREAM_REJECTED|LISTING_MISSING|STOCK_CODE_EXISTS|RESULT_UNCONFIRMED|LOCAL_VALIDATION)\]\s+.*?\((\d+)\s+urun\):\s?(.*)$", RegexOptions.Singleline)]
    private static partial Regex EncodedGroupRegex();

    [GeneratedRegex(@"\s+\|\s+(?=\[[A-Z_]+\]|Otomatik katalog:)")]
    private static partial Regex EncodedGroupSeparatorRegex();
}

