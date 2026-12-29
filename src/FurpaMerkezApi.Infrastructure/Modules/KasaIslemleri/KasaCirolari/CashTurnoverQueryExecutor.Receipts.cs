using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaCirolari;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo.Models;
using Microsoft.EntityFrameworkCore;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaCirolari;

public sealed partial class CashTurnoverQueryExecutor
{
    private readonly record struct ReceiptKey(int Branch, DateTime Day, string Register, string Number, string Fallback);

    private sealed class OverviewReceipt(ReceiptKey key, DateTime time, double sales)
    {
        public ReceiptKey Key { get; } = key;
        public DateTime Time { get; set; } = time;
        public double Sales { get; set; } = sales;
        public bool Furpara { get; set; }
        public bool DiscountCard { get; set; }
        public IReadOnlyCollection<NewPaymentSaleRow> Payments { get; private set; } = [];

        public void AddPayment(NewPaymentSaleRow payment)
        {
            // Aynı fiş kaydı tekrar gelirse aynı ödeme kimliğini iki kez sayma.
            // Aynı tutarlı fakat farklı kimlikli çekler ayrı tahsilatlardır.
            if (Payments.Count == 0)
            {
                Payments = [payment];
                return;
            }
            if (Payments.Any(row => row.PaymentId == payment.PaymentId)) return;
            if (Payments is not List<NewPaymentSaleRow> list)
            {
                list = [.. Payments];
                Payments = list;
            }
            list.Add(payment);
        }
    }

    private async Task<ILookup<int, OverviewReceipt>> ReadOverviewReceiptsAsync(
        IQueryable<ShopigoReceivedSale> sales, CancellationToken cancellationToken)
    {
        // Brüt ve tahsilatı ayrı zamanlarda sorgulamak, arada gelen fişin sadece
        // ödemesini rapora katıyordu. Sol birleşim ödemesiz fişleri de korur.
        var cards = shopigoCiroDbContext.Set<ShopigoGroupCode>()
            .Where(row => row.Type == "customer" && row.Code != null && row.Code != "")
            .Select(row => row.Code).Distinct();
        var payments = shopigoCiroDbContext.Payments.AsNoTracking()
            .Where(p => p.DeletedAt == null && p.Refunded == 0 && p.SaleUuid != null && p.SaleUuid != "");
        var query =
            from sale in sales
            join code in cards on sale.Customer equals code into matches
            from card in matches.DefaultIfEmpty()
            join p in payments on sale.Uuid equals p.SaleUuid into paymentRows
            from payment in paymentRows.DefaultIfEmpty()
            select new
            {
                sale.Id, sale.Uuid, sale.ReceiptNumber, sale.Subeno, sale.Kasano,
                Time = sale.ReceivedAt!.Value, Sales = sale.TotalPrice ?? 0d,
                Furpara = sale.Customer != null && sale.Customer.Length >= 15 && sale.Customer.StartsWith("2012"),
                DiscountCard = card != null,
                PaymentId = (int?)payment.Id, payment.PaymentMethodId, payment.PaymentMethod,
                payment.CekNo, payment.Amount
            };

        var receipts = new Dictionary<ReceiptKey, OverviewReceipt>();
        await foreach (var row in query.AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var number = row.ReceiptNumber ?? "";
            var fallback = number.Length != 0 ? "" : string.IsNullOrEmpty(row.Uuid) ? $"id:{row.Id}" : row.Uuid;
            var key = new ReceiptKey(ParseInt(row.Subeno ?? ""), row.Time.Date, row.Kasano ?? "", number, fallback);
            if (!receipts.TryGetValue(key, out var receipt))
            {
                receipt = new OverviewReceipt(key, row.Time, row.Sales);
                receipts.Add(key, receipt);
            }
            receipt.Furpara |= row.Furpara;
            receipt.DiscountCard |= row.DiscountCard;
            receipt.Sales = Math.Max(receipt.Sales, row.Sales);
            if (row.Time > receipt.Time) receipt.Time = row.Time;
            if (row.PaymentId is int id)
            {
                receipt.AddPayment(new NewPaymentSaleRow(key.Day, row.Subeno ?? "", key.Register, "",
                    row.Uuid ?? "", id,
                    BuildMethodKey(row.PaymentMethodId, row.PaymentMethod, row.CekNo), row.Amount ?? 0d));
            }
        }
        return receipts.Values.ToLookup(receipt => receipt.Key.Branch);
    }

    private static CashTurnoverReceiptGapDto[] FindReceiptGaps(
        IEnumerable<OverviewReceipt> receipts, IReadOnlyDictionary<MethodKey, PaymentMethodInfo> methods)
    {
        var differences = new List<CashTurnoverReceiptGapDto>();
        foreach (var receipt in receipts)
        {
            var collected = receipt.Payments.Sum(p => methods[p.Method].Category == ShopigoPaymentCategory.None ? 0d : p.Amount);
            var difference = Round(Round(receipt.Sales) - Round(collected));
            if (difference == 0) continue;
            differences.Add(new CashTurnoverReceiptGapDto(receipt.Time, receipt.Key.Register, receipt.Key.Number,
                Round(receipt.Sales), Round(collected), difference));
        }
        return differences.OrderByDescending(r => Math.Abs(r.Difference)).ThenBy(r => r.ReceivedAt).ToArray();
    }
}
