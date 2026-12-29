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

        if (ShopigoPaymentClassifier.IsVoucher(id, code, cekNo))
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
                return new PaymentMethodInfo(null, CheckVoucherMethodName, null, null, ShopigoPaymentCategory.GiftCard);
            }

            var row = methods.FirstOrDefault(m => m.Id == key.Id);
            if (row == null && !key.Id.HasValue && int.TryParse(key.Code, out var code) && code > 0)
            {
                var candidates = methods.Where(m => m.PavoMediator == code).ToArray();
                if (candidates.Length == 1) row = candidates[0];
            }

            var name = FirstNonEmpty(row?.Name, $"Tanımsız ({key.Id?.ToString() ?? key.Code})");
            var category = ShopigoPaymentClassifier.Classify(row?.PavoType, row?.Name);
            return new PaymentMethodInfo(row?.Id ?? key.Id, name, row?.PavoType, row?.PavoMediator, category);
        });
    }

    // Kasa Ciroları mevcut kategori adlarını kullanmaya devam eder.
    private static string OverviewCategory(ShopigoPaymentCategory category) => category switch
    {
        ShopigoPaymentCategory.CreditCard => "Credit",
        ShopigoPaymentCategory.None => "NonCollection",
        _ => category.ToString()
    };

    private static YeniKasaPaymentMethodItemDto[] SummarizeMethods(
        IEnumerable<NewPaymentSaleRow> rows, IReadOnlyDictionary<MethodKey, PaymentMethodInfo> methods) =>
        rows.GroupBy(row => row.Method).Select(group =>
        {
            var info = methods[group.Key];
            var amount = Round(group.Sum(row => row.Amount));
            return new YeniKasaPaymentMethodItemDto(group.Key.Code, info.Name,
                OverviewCategory(info.Category),
                info.Id, info.PavoMediator, info.PavoType, group.Count(), amount,
                info.Category != ShopigoPaymentCategory.Unknown,
                group.Select(row => row.SaleUuid).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                info.Category == ShopigoPaymentCategory.None ? 0d : amount);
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
