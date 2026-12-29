namespace FurpaMerkezApi.Infrastructure.Persistence.Furpa.Models;

public sealed class BranchRegisterDevice
{
    public long Id { get; set; }
    public int? BranchNo { get; set; }
    public int? CashRegisterNo { get; set; }
    public string? SerialNumber { get; set; }
}
