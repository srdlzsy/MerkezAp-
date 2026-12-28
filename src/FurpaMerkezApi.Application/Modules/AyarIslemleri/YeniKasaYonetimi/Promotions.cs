namespace FurpaMerkezApi.Application.Modules.AyarIslemleri.YeniKasaYonetimi;

public sealed record ProductOffer(string RequiredInventoryCode, decimal RequiredQuantity,
    string DiscountedInventoryCode, decimal DiscountedQuantity, string DiscountType, decimal Value,
    string? RequiredInventoryName = null, string? DiscountedInventoryName = null);

public sealed record PromotionRule
{
    public string DiscountType { get; init; } = "PERCENTAGE";
    public decimal Value { get; init; }
    public decimal MinPurchasePrice { get; init; }
    public decimal MinPurchaseQuantity { get; init; }
    public decimal MinRequiredPrice { get; init; }
    public decimal RequiredGroupQuantity { get; init; }
    public decimal DiscountedGroupQuantity { get; init; }
    public decimal MaxDiscountedQuantity { get; init; }
    public string? DiscountedProductCode { get; init; }
    public string? DiscountedInventoryName { get; init; }
    public int[] Groups { get; init; } = [];
    public int[] RequiredGroups { get; init; } = [];
    public int[] DiscountedGroups { get; init; } = [];
    public ProductOffer[] ProductDiscounts { get; init; } = [];
}
public sealed record PromotionInput(string Name, string Code, DateTime StartDate, DateTime EndDate,
    bool AllBranches, int[] BranchIds, PromotionRule Rule, string? Version = null);
public sealed record PromotionItem(int Id, PromotionInput Campaign, bool Enabled, string Status, string? ReadOnlyReason);
public sealed record PromotionBranch(int Id, int WarehouseNo, string Name);
public sealed record PromotionGroup(int Id, string Name, string Type, int MemberCount, string Version);
public sealed record PromotionCatalog(List<PromotionItem> Items, List<PromotionBranch> Branches,
    List<PromotionGroup> Groups);
public sealed record PromotionProduct(string Code, string Name, bool Blocked, bool Listed, bool InventoryBlocked);
public sealed record PromotionChange(string Version);
public sealed record PromotionGroupChange(string Type, string Name, string[] Add, string[] Remove, string? Version = null);
public sealed record PromotionBlockChange(string Code, bool Listed);
public sealed record PromotionMember(int Id, string Code, string Name);
public sealed record PromotionSales(int PromotionId, string Name, string Code, int WarehouseNo,
    int ReceiptCount, decimal Gross, decimal Discount, decimal Net, decimal AverageBasket);

public interface IShopigoPromotionService
{
    Task<PromotionCatalog> CatalogAsync(CancellationToken ct);
    Task<List<PromotionProduct>> ProductsAsync(string? search, bool blocked, CancellationToken ct);
    Task<PromotionItem> SaveAsync(int? id, PromotionInput input, CancellationToken ct);
    Task ChangeStateAsync(int id, string version, string action, CancellationToken ct);
    Task<List<PromotionMember>> MembersAsync(int id, string type, string? search, int offset, CancellationToken ct);
    Task<int> SaveGroupAsync(int? id, PromotionGroupChange change, CancellationToken ct);
    Task DeleteGroupAsync(int id, string type, string version, CancellationToken ct);
    Task BlockAsync(PromotionBlockChange change, CancellationToken ct);
    Task<List<PromotionSales>> SalesAsync(DateTime from, DateTime to, int? warehouseNo, string? register,
        string? cashier, string? receipt, int? promotionId, CancellationToken ct);
}
