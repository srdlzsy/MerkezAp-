namespace FurpaMerkezApi.Infrastructure.Persistence.Shopigo.Models;

public sealed class ShopigoReceivedSale
{
    public int Id { get; set; }

    public string? Uuid { get; set; }

    public string? Status { get; set; }

    public string? InitiatedBy { get; set; }

    public string? Customer { get; set; }

    public string? ReceiptNumber { get; set; }

    public string? InvoiceNo { get; set; }

    public string? DocumentNo { get; set; }

    public string? SaleNumber { get; set; }

    public double? TotalPrice { get; set; }

    public int? PromotionId { get; set; }
    public double? OriginalPrice { get; set; }
    public double? Discount { get; set; }

    public double? RemainingAmount { get; set; }

    public DateTime? ReceivedAt { get; set; }

    public string? MarketId { get; set; }

    public string? Subeno { get; set; }

    public string? Kasano { get; set; }

    public int? MikroyaAktarildi { get; set; }

    public int Transferred { get; set; }

    public int SyncTransferred { get; set; }

    public string? CihazSeriNo { get; set; }

    public Guid? Ettn { get; set; }

    public bool? IsRefund { get; set; }

    public DateTime? CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }
}
