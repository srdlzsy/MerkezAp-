namespace FurpaMerkezApi.Infrastructure.Persistence.Shopigo.Models;

public sealed class ShopigoSaleRefund
{
    public string Uuid { get; set; } = string.Empty;

    public string? SaleUuid { get; set; }

    public string? MarketId { get; set; }

    public string? ReceiptNumber { get; set; }

    public double? TotalRefundAmount { get; set; }

    public int? MikroyaAktarildi { get; set; }

    public DateTime? ReceivedAt { get; set; }

    public DateTime? CreatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }
}
