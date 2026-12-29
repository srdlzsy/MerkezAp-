namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri;

internal enum ShopigoPaymentCategory
{
    None, Cash, CreditCard, GiftCard, Online, StoreCard, Other, Unknown
}

internal static class ShopigoPaymentClassifier
{
    // Aracı kodu 0 bir sağlayıcıyı tanımlamaz. Çek bilgisi ayrıca değerlendirilir.
    public static bool IsVoucher(int? id, string code, string? checkNumber) =>
        id is not > 0 && code is "" or "0" && !string.IsNullOrWhiteSpace(checkNumber);

    public static ShopigoPaymentCategory Classify(int? type, string? name)
    {
        if (type is null) return ShopigoPaymentCategory.Unknown;
        return type switch
        {
            1 => ShopigoPaymentCategory.Cash,
            2 => ShopigoPaymentCategory.CreditCard,
            3 or 13 => ShopigoPaymentCategory.GiftCard,
            14 => ShopigoPaymentCategory.None,
            22 => ShopigoPaymentCategory.Online,
            _ => FromName(name ?? string.Empty)
        };
    }

    private static ShopigoPaymentCategory FromName(string value)
    {
        var name = new string(value.Where(c => !char.IsWhiteSpace(c) && c != '-' && c != '_').ToArray())
            .Replace('İ', 'I').ToLowerInvariant().Replace('ı', 'i').Replace('ö', 'o').Replace('ğ', 'g');
        if (name.Contains("odemesiz")) return ShopigoPaymentCategory.None;
        if (name.Contains("nakit") || name == "cash") return ShopigoPaymentCategory.Cash;
        if (name.Contains("online") || name.Contains("vadeli")) return ShopigoPaymentCategory.Online;
        if (name.Contains("furpa") || name.Contains("magazakart")) return ShopigoPaymentCategory.StoreCard;
        if (name.Contains("kredikart") || name.Contains("creditcard")) return ShopigoPaymentCategory.CreditCard;
        if (new[] { "multinet", "ticket", "metropol", "gift", "setcard", "tokenflex", "pluxee", "sodexo", "yemek" }.Any(name.Contains))
            return ShopigoPaymentCategory.GiftCard;
        return ShopigoPaymentCategory.Other;
    }
}
