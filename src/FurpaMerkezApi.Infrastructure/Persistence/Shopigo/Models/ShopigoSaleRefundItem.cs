namespace FurpaMerkezApi.Infrastructure.Persistence.Shopigo.Models;

public sealed class ShopigoSaleRefundItem
{
    public int Id { get; set; }

    public string? RefundUuid { get; set; }

    public DateTime? DeletedAt { get; set; }
}
