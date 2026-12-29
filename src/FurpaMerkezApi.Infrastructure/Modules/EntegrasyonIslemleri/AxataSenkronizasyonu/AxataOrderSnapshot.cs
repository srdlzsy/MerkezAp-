using FurpaMerkezApi.Application.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

// Compare the whole document, but only mark lines included by the movement's payload rules.
internal sealed record AxataOrderSnapshot(
    string Serie, int Number, int WarehouseNo, bool IsWarehouse, bool IsIssued,
    IReadOnlyCollection<AxataOrderSnapshot.Line> Lines, Guid[] SentIds)
{
    internal sealed record Line(
        Guid Id, int LineNo, string StockCode, double Quantity, double Delivered,
        int OutWarehouse, int InWarehouse, string CustomerCode, bool Closed);

    internal sealed record CurrentLine(Line Value, bool Sent, DateTime? LastUpdate);

    internal static AxataOrderSnapshot From(WarehouseOrderDetailDto detail, WarehouseOrderListDirection direction)
    {
        var h = detail.Header;
        var lines = detail.Items.Select(i => new Line(
            i.LineGuid ?? Guid.Empty, i.LineNo, i.StockCode, i.Quantity, i.DeliveredQuantity,
            h.OutWarehouseNo, h.InWarehouseNo, string.Empty, i.IsClosed)).ToArray();
        return new(h.DocumentSerie, h.DocumentOrderNo, h.WarehouseNo, true,
            direction == WarehouseOrderListDirection.Issued, lines, lines.Select(i => i.Id).ToArray());
    }

    internal static bool IncludeCompanyLine(CompanyOrderLineItemDto item, CompanyOrderListDirection direction) =>
        item.RemainingQuantity > 0 || (direction == CompanyOrderListDirection.Issued && item.Quantity > 0);

    internal static AxataOrderSnapshot From(CompanyOrderDetailDto detail, CompanyOrderListDirection direction)
    {
        var h = detail.Header;
        return new(h.DocumentSerie, h.DocumentOrderNo, h.WarehouseNo, false,
            direction == CompanyOrderListDirection.Issued,
            detail.Items.Select(i => new Line(i.OrderGuid, i.LineNo, i.StockCode, i.Quantity,
                i.DeliveredQuantity, 0, 0, h.CustomerCode, i.IsClosed)).ToArray(),
            detail.Items.Where(i => IncludeCompanyLine(i, direction)).Select(i => i.OrderGuid).ToArray());
    }

    internal CurrentLine[] Validate(IReadOnlyCollection<CurrentLine> current, bool beforeSend)
    {
        var expected = Lines.ToHashSet();
        if (SentIds.Length == 0 || current.Count != Lines.Count ||
            Lines.Any(i => i.Id == Guid.Empty) || Lines.Select(i => i.Id).Distinct().Count() != Lines.Count ||
            !expected.SetEquals(current.Select(i => i.Value)))
        {
            var action = beforeSend ? "AXATA’ya gönderilmedi." : "Mikro gönderim işareti doğrulanamadı. AXATA kaydını kontrol edin.";
            throw new AxataOutboundOrderValidationException(
                $"Sipariş satırları değişti veya eksik. Belge={Serie}.{Number}, Beklenen={Lines.Count}, Mikro={current.Count}. {action}");
        }

        var ids = SentIds.ToHashSet();
        var sent = current.Where(i => ids.Contains(i.Value.Id)).ToArray();
        if (sent.Length != SentIds.Length || (beforeSend && sent.Any(i => i.Sent)))
        {
            throw new AxataOutboundOrderValidationException(
                $"Siparişin gönderim işaretleri uyuşmuyor. Belge={Serie}.{Number}. AXATA kaydını kontrol edin.");
        }

        return sent;
    }
}
