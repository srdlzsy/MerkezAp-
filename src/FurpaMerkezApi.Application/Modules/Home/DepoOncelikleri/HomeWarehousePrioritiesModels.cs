namespace FurpaMerkezApi.Application.Modules.Home.DepoOncelikleri;

public interface IHomeWarehousePrioritiesService
{
    Task<HomePriorityPageDto> GetDocumentsAsync(HomeWarehousePrioritiesRequest request,
        string priorityCode, int page, int pageSize, CancellationToken cancellationToken);

    Task<HomeWarehousePrioritiesDto> GetAsync(
        HomeWarehousePrioritiesRequest request,
        CancellationToken cancellationToken);
}

public sealed record HomeWarehousePrioritiesRequest(
    DateOnly Date,
    int? WarehouseNo,
    string? WarehouseName,
    Guid UserId,
    DateOnly? StartDate = null,
    DateOnly? EndDate = null)
{
    public IReadOnlyDictionary<string, int?>? ModuleScopes { get; init; }
    public bool Refresh { get; init; }
}

public static class HomePriorityModules
{
    public const string Shipment = "sevk-islemleri.giden-depolar-arasi-sevkler";
    public const string Return = "iade-islemleri.giden-depo-iadeleri";
    public const string CompanyShipment = "sevk-islemleri.giden-firma-sevkleri";
    public const string CompanyReturn = "iade-islemleri.firma-iadeleri";
    public const string Receiving = "mal-kabul-islemleri.depo-mal-kabulleri";
    public const string Order = "siparis-islemleri.verilen-depo-siparisleri";
    public const string CompanyOrder = "siparis-islemleri.verilen-firma-siparisleri";
    public const string Flow = "operasyon-islemleri.belge-akis-takibi";
    public const string Anomaly = "stok-islemleri.stok-anomali-merkezi";
    public static IReadOnlyList<string> All { get; } =
        [Shipment, Return, CompanyShipment, CompanyReturn, Receiving, Order, CompanyOrder, Flow, Anomaly];
}

public sealed record HomePriorityDocumentDto(
    string Module, string DocumentType, string DocumentSerie, int DocumentOrderNo,
    int SourceWarehouseNo, int? TargetWarehouseNo, DateOnly DocumentDate,
    string Status, int WaitingDays, string? FlowKey = null, Guid? FlowId = null,
    string DespatchAction = "none");

public sealed record HomePriorityPageDto(
    string PriorityCode, int Page, int PageSize, int TotalCount,
    IReadOnlyCollection<HomePriorityDocumentDto> Items, DateTime GeneratedAtUtc,
    IReadOnlyCollection<string> Warnings);


public sealed record HomeWarehousePrioritiesDto(
    DateOnly Date,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    string WarehouseName,
    string OverallStatus,
    string Headline,
    IReadOnlyCollection<HomePriorityMetricDto> Metrics,
    IReadOnlyCollection<HomePriorityItemDto> Priorities,
    IReadOnlyCollection<HomeQuickActionDto> QuickActions)
{
    public DateOnly StartDate { get; init; }
    public DateOnly EndDate { get; init; }
    public bool IsDateRange { get; init; }
    public bool FromCache { get; init; }
    public DateTime? SnapshotAtUtc { get; init; }
    public IReadOnlyCollection<string> Warnings { get; init; } = [];
    public IReadOnlyCollection<string> DocumentCodes { get; init; } = [];
}

public sealed record HomePriorityMetricDto(
    string Code,
    string Label,
    int Value,
    string Severity,
    string? Route);

public sealed record HomePriorityItemDto(
    string Code,
    string Severity,
    string Title,
    string Description,
    int Count,
    string Route);

public sealed record HomeQuickActionDto(
    string Code,
    string Label,
    string Route,
    string? PermissionCode);
