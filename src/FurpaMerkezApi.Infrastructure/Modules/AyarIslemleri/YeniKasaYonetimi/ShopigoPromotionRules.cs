using System.Text.Json;
using System.Text.Json.Nodes;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.YeniKasaYonetimi;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.YeniKasaYonetimi;

internal static class ShopigoPromotionRules
{
    private static readonly JsonSerializerOptions Snake = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    internal static bool Supported(string code) => code is "PUF1" or "PTI1" or "PUI1" or "PUI2" or "PUI3";

    internal static PromotionRule Decode(string code, string parameters)
    {
        var json = JsonNode.Parse(parameters)!.AsObject();
        int[] Ids(string name) => json[name] switch
        {
            JsonArray a => a.Deserialize<int[]>()!,
            JsonValue v => [v.GetValue<int>()],
            _ => []
        };
        var rule = json.Deserialize<PromotionRule>(Snake)!;
        return rule with { RequiredGroups = Ids("required_group_id"), DiscountedGroups = Ids("discounted_group_id") };
    }

    internal static string Encode(PromotionInput input, int typeId)
    {
        var r = input.Rule;
        object fields = input.Code switch
        {
            "PUF1" => new { r.ProductDiscounts },
            "PTI1" => new { r.MinPurchasePrice, r.DiscountType, r.Value, customers = Array.Empty<int>(),
                r.Groups, payment_methods = Array.Empty<int>(), branches = input.BranchIds },
            "PUI1" => new { r.MinPurchaseQuantity, r.DiscountType, r.Value, r.Groups },
            "PUI2" => new { r.MinRequiredPrice, r.DiscountType, r.Value, required_group_id = r.RequiredGroups.Single(),
                r.DiscountedProductCode, r.DiscountedInventoryName, r.MaxDiscountedQuantity },
            "PUI3" => new { r.MinRequiredPrice, r.DiscountType, r.Value, r.RequiredGroupQuantity,
                r.DiscountedGroupQuantity, required_group_id = r.RequiredGroups, discounted_group_id = r.DiscountedGroups },
            _ => throw new ArgumentException("Bu kampanya tipinin yazma şablonu doğrulanmadı.")
        };
        var json = JsonSerializer.SerializeToNode(fields, Snake)!.AsObject();
        json["promotion_type_id"] = typeId;
        return json.ToJsonString();
    }

    internal static int[] GroupIds(PromotionInput p) => p.Code switch
    {
        "PUI1" or "PTI1" => p.Rule.Groups,
        "PUI2" => p.Rule.RequiredGroups,
        "PUI3" => p.Rule.RequiredGroups.Concat(p.Rule.DiscountedGroups).Distinct().ToArray(),
        _ => []
    };

    internal static IEnumerable<string> Codes(PromotionInput p) => p.Code switch
    {
        "PUF1" => p.Rule.ProductDiscounts.SelectMany(row => new[] { row.RequiredInventoryCode, row.DiscountedInventoryCode }),
        "PUI2" => [p.Rule.DiscountedProductCode!],
        _ => []
    };

    internal static bool Overlaps(PromotionInput a, PromotionInput b) =>
        a.StartDate < b.EndDate && b.StartDate < a.EndDate &&
        (a.AllBranches || b.AllBranches || a.BranchIds.Intersect(b.BranchIds).Any());

    internal static void Validate(PromotionInput p)
    {
        if (!Supported(p.Code) || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 200 ||
            p.StartDate == default || p.StartDate.Kind != DateTimeKind.Unspecified ||
            p.EndDate.Kind != DateTimeKind.Unspecified || p.EndDate <= p.StartDate)
            throw new ArgumentException("Geçerli ad, kampanya tipi ve yerel başlangıç/bitiş saati girin.");

        if (p.BranchIds is null || p.AllBranches != (p.BranchIds.Length == 0) ||
            p.BranchIds.Any(id => id <= 0) || p.BranchIds.Distinct().Count() != p.BranchIds.Length)
            throw new ArgumentException("Tüm şubeleri açıkça seçin veya şube belirtin.");
        var r = p.Rule ?? throw new ArgumentException("Kural eksik.");
        if (r.RequiredGroups is null || r.DiscountedGroups is null || r.Groups is null || r.ProductDiscounts is null)
            throw new ArgumentException("Eksik kural alanı.");

        static bool ValidIds(int[] ids) => ids.Length is > 0 and <= 500 &&
            ids.All(id => id > 0) && ids.Distinct().Count() == ids.Length;
        static bool Positive(decimal value) => value is > 0 and <= 1000000;
        static bool ValidDiscount(string kind, decimal value) => kind switch
        {
            "PERCENTAGE" => value is > 0 and <= 100,
            "FIXED" => value is >= 0 and <= 1000000,
            _ => false
        };

        if (p.Code == "PUF1")
        {
            if (r.ProductDiscounts.Length is 0 or > 1000 ||
                r.ProductDiscounts.Any(x => x is null || string.IsNullOrWhiteSpace(x.RequiredInventoryCode) ||
                    string.IsNullOrWhiteSpace(x.DiscountedInventoryCode) ||
                    !Positive(x.RequiredQuantity) || !Positive(x.DiscountedQuantity) ||
                    (x.RequiredInventoryCode == x.DiscountedInventoryCode && x.DiscountedQuantity > x.RequiredQuantity) ||
                    !ValidDiscount(x.DiscountType, x.Value)) ||
                r.ProductDiscounts.DistinctBy(x => (x.RequiredInventoryCode, x.DiscountedInventoryCode)).Count() != r.ProductDiscounts.Length)
                throw new ArgumentException("Ürün kodu, miktar, indirim veya tekrar eden kampanya satırlarını kontrol edin.");
            return;
        }

        if (!ValidDiscount(r.DiscountType, r.Value) || r.MinRequiredPrice < 0 || r.MinPurchasePrice < 0 ||
            (p.Code == "PTI1" && !ValidIds(r.Groups)) ||
            (p.Code == "PUI1" && (!ValidIds(r.Groups) || !Positive(r.MinPurchaseQuantity))) ||
            (p.Code == "PUI2" && (!ValidIds(r.RequiredGroups) || r.RequiredGroups.Length != 1 ||
                string.IsNullOrWhiteSpace(r.DiscountedProductCode) || !Positive(r.MaxDiscountedQuantity))) ||
            (p.Code == "PUI3" && (!ValidIds(r.RequiredGroups) || !ValidIds(r.DiscountedGroups) ||
                !Positive(r.RequiredGroupQuantity) || !Positive(r.DiscountedGroupQuantity))))
            throw new ArgumentException("Kampanya gruplarını, eşik, miktar ve indirim değerlerini kontrol edin.");
    }
}
