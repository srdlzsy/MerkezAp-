namespace FurpaMerkezApi.Domain.Entities;

public sealed class TrendyolGoProductBarcodeMapping
{
    private TrendyolGoProductBarcodeMapping()
    {
        StockCode = string.Empty;
        MikroBarcode = string.Empty;
        TrendyolBarcode = string.Empty;
        MatchSource = string.Empty;
    }

    public TrendyolGoProductBarcodeMapping(
        Guid id,
        long storeId,
        string stockCode,
        int unitPointer,
        string mikroBarcode,
        string trendyolBarcode,
        string matchSource,
        DateTime updatedAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("Mapping id can not be empty.", nameof(id));
        Id = id;
        StoreId = storeId;
        StockCode = stockCode;
        UnitPointer = unitPointer;
        MikroBarcode = string.Empty;
        TrendyolBarcode = string.Empty;
        MatchSource = string.Empty;
        CreatedAtUtc = NormalizeUtc(updatedAtUtc);
        Update(mikroBarcode, trendyolBarcode, matchSource, updatedAtUtc);
    }

    public Guid Id { get; private set; }
    public long StoreId { get; private set; }
    public string StockCode { get; private set; }
    public int UnitPointer { get; private set; }
    public string MikroBarcode { get; private set; } = string.Empty;
    public string TrendyolBarcode { get; private set; } = string.Empty;
    public string MatchSource { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public void Update(
        string mikroBarcode,
        string trendyolBarcode,
        string matchSource,
        DateTime updatedAtUtc)
    {
        if (StoreId <= 0) throw new ArgumentOutOfRangeException(nameof(StoreId));
        if (string.IsNullOrWhiteSpace(StockCode)) throw new ArgumentException("Stock code is required.", nameof(StockCode));
        if (UnitPointer <= 0) throw new ArgumentOutOfRangeException(nameof(UnitPointer));
        if (string.IsNullOrWhiteSpace(mikroBarcode)) throw new ArgumentException("Mikro barcode is required.", nameof(mikroBarcode));
        if (string.IsNullOrWhiteSpace(trendyolBarcode)) throw new ArgumentException("Trendyol barcode is required.", nameof(trendyolBarcode));

        StockCode = StockCode.Trim();
        MikroBarcode = mikroBarcode.Trim();
        TrendyolBarcode = trendyolBarcode.Trim();
        MatchSource = string.IsNullOrWhiteSpace(matchSource) ? "Automatic" : matchSource.Trim();
        UpdatedAtUtc = NormalizeUtc(updatedAtUtc);
        IsActive = true;
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
}
