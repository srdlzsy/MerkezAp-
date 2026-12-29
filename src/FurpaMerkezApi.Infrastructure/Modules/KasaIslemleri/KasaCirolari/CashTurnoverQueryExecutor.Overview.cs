using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaCiroAktarimi;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaCirolari;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.YeniKasaAnalizleri;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaCirolari;

public sealed partial class CashTurnoverQueryExecutor
{
    private const string CheckVoucherMethodCode = "CEK";
    private const string CheckVoucherMethodName = "Hediye / Alışveriş Çeki";

    private static MethodKey BuildMethodKey(int? paymentMethodId, string? paymentMethodCode, string? cekNo)
    {
        var id = paymentMethodId is > 0 ? paymentMethodId : null;
        var code = paymentMethodCode?.Trim() ?? string.Empty;

        if (!id.HasValue && (code.Length == 0 || code == "0") && !string.IsNullOrWhiteSpace(cekNo))
        {
            return new MethodKey(null, CheckVoucherMethodCode);
        }

        return new MethodKey(id, code);
    }

    private async Task<KasaCiroBranchDto[]> LoadMissingBranchesAsync(
        CashTurnoverOverviewRequest request, IReadOnlyCollection<CashTurnoverBranchOverviewItemDto> rows,
        CancellationToken cancellationToken)
    {
        var active = await mikroDbContext.DEPOLARs.AsNoTracking()
            .Where(w => w.dep_no >= 101 && w.dep_no <= 300 && w.dep_iptal != true && w.dep_hidden != true &&
                        (!request.WarehouseNo.HasValue || w.dep_no == request.WarehouseNo))
            .Select(w => new KasaCiroBranchDto(w.dep_no!.Value, w.dep_adi ?? "", w.dep_bolge_kodu ?? ""))
            .ToListAsync(cancellationToken);
        var present = rows.Where(row => row.GrossSalesTotal > 0).Select(row => row.BranchNo).ToHashSet();
        var missing = active.Where(branch => !present.Contains(branch.BranchNo)).DistinctBy(b => b.BranchNo)
            .OrderBy(b => b.BranchNo).ToArray();
        if (request.Source != CashTurnoverSource.New || missing.Length == 0)
            return missing;

        var enabled = await LoadBranchLookupAsync(missing.Select(b => b.BranchNo), cancellationToken);
        return missing.Where(b => enabled.ContainsKey(b.BranchNo)).ToArray();
    }

    private static CashTurnoverTrendDto[] MergeTrend(IEnumerable<CashTurnoverBranchOverviewItemDto> branches) =>
        branches.SelectMany(row => row.Trend).GroupBy(point => point.Period).OrderBy(group => group.Key)
            .Select(group => new CashTurnoverTrendDto(group.Key, Round(group.Sum(p => p.Amount)), group.Sum(p => p.ReceiptCount)))
            .ToArray();

    private async Task<Dictionary<MethodKey, PaymentMethodInfo>> LoadPaymentMethodLookupAsync(
        IEnumerable<MethodKey> keys, CancellationToken cancellationToken)
    {
        var requested = keys.Distinct().ToArray();
        if (requested.Length == 0) return [];

        // Aynı aracı kodu birden çok sağlayıcı kullanabilir. Tarihsel kayıtlar pasif yöntemlere de bağlanabilir.
        var methods = await shopigoCiroDbContext.PaymentMethods.AsNoTracking().ToArrayAsync(cancellationToken);
        return requested.ToDictionary(key => key, key =>
        {
            if (!key.Id.HasValue && string.Equals(key.Code, CheckVoucherMethodCode, StringComparison.Ordinal))
            {
                return new PaymentMethodInfo(null, CheckVoucherMethodName, null, null, PaymentCategory.GiftCard);
            }

            var row = methods.FirstOrDefault(m => m.Id == key.Id);
            if (row == null && !key.Id.HasValue && int.TryParse(key.Code, out var code) && code > 0)
            {
                var candidates = methods.Where(m => m.PavoMediator == code).ToArray();
                if (candidates.Length == 1) row = candidates[0];
                else if (candidates.Length > 1 && candidates.All(m => m.PavoType == 22))
                    return new PaymentMethodInfo(null, "Online (sağlayıcı belirsiz)", 22, code, PaymentCategory.Online);
            }

            var name = FirstNonEmpty(row?.Name, $"Tanımsız ({key.Id?.ToString() ?? key.Code})");
            var category = row?.PavoType switch
            {
                1 => PaymentCategory.Cash,
                2 => PaymentCategory.Credit,
                3 or 13 => PaymentCategory.GiftCard,
                14 => PaymentCategory.None,
                22 => PaymentCategory.Online,
                _ => ClassifyName(row?.Name ?? key.Code, row != null)
            };
            return new PaymentMethodInfo(row?.Id ?? key.Id, name, row?.PavoType, row?.PavoMediator, category);
        });
    }

    private static PaymentCategory ClassifyName(string value, bool known)
    {
        var name = NormalizeToken(value).Replace('ı', 'i').Replace('ö', 'o').Replace('ğ', 'g');
        if (name.Contains("odemesiz")) return PaymentCategory.None;
        if (name.Contains("nakit") || name == "cash") return PaymentCategory.Cash;
        if (name.Contains("online") || name.Contains("vadeli")) return PaymentCategory.Online;
        if (name.Contains("furpa") || name.Contains("magazakart")) return PaymentCategory.StoreCard;
        if (name.Contains("kredikart") || name.Contains("creditcard")) return PaymentCategory.Credit;
        if (new[] { "multinet", "ticket", "metropol", "gift", "setcard", "tokenflex", "pluxee", "yemekkart" }.Any(name.Contains))
            return PaymentCategory.GiftCard;
        return known ? PaymentCategory.Other : PaymentCategory.Unknown;
    }

    private static YeniKasaPaymentMethodItemDto[] SummarizeMethods(
        IEnumerable<NewPaymentSaleRow> rows, IReadOnlyDictionary<MethodKey, PaymentMethodInfo> methods) =>
        rows.GroupBy(row => row.Method).Select(group =>
        {
            var info = methods[group.Key];
            var amount = Round(group.Sum(row => row.Amount));
            return new YeniKasaPaymentMethodItemDto(group.Key.Code, info.Name,
                info.Category == PaymentCategory.None ? "NonCollection" : info.Category.ToString(),
                info.Id, info.PavoMediator, info.PavoType, group.Count(), amount,
                info.Category != PaymentCategory.Unknown,
                group.Select(row => row.SaleUuid).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                info.Category == PaymentCategory.None ? 0d : amount);
        }).OrderByDescending(item => item.Amount).ToArray();

    private static YeniKasaPaymentMethodItemDto[] MergeMethods(IEnumerable<YeniKasaPaymentMethodItemDto> items) =>
        items.GroupBy(row => (row.PaymentMethodId, row.PaymentMethodCode)).Select(group => group.First() with
        {
            Amount = Round(group.Sum(row => row.Amount)),
            CollectionAmount = Round(group.Sum(row => row.CollectionAmount)),
            PaymentLineCount = group.Sum(row => row.PaymentLineCount),
            ReceiptCount = group.Sum(row => row.ReceiptCount)
        }).OrderByDescending(item => item.Amount).ToArray();
}
