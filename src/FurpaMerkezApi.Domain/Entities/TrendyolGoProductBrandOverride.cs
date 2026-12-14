namespace FurpaMerkezApi.Domain.Entities;

public sealed class TrendyolGoProductBrandOverride
{
    private TrendyolGoProductBrandOverride()
    {
        StockCode = string.Empty;
        TrendyolBrandName = string.Empty;
        UpdatedBy = string.Empty;
    }

    public TrendyolGoProductBrandOverride(
        Guid id,
        string stockCode,
        long trendyolBrandId,
        string? trendyolBrandName,
        string updatedBy,
        DateTime updatedAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("Override id can not be empty.", nameof(id));
        Id = id;
        Update(stockCode, trendyolBrandId, trendyolBrandName, updatedBy, updatedAtUtc);
        CreatedAtUtc = UpdatedAtUtc;
    }

    public Guid Id { get; private set; }
    public string StockCode { get; private set; } = string.Empty;
    public long TrendyolBrandId { get; private set; }
    public string TrendyolBrandName { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public string UpdatedBy { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public void Update(
        string stockCode,
        long trendyolBrandId,
        string? trendyolBrandName,
        string updatedBy,
        DateTime updatedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(stockCode)) throw new ArgumentException("Stock code is required.", nameof(stockCode));
        if (trendyolBrandId <= 0) throw new ArgumentOutOfRangeException(nameof(trendyolBrandId));
        StockCode = stockCode.Trim();
        TrendyolBrandId = trendyolBrandId;
        TrendyolBrandName = string.IsNullOrWhiteSpace(trendyolBrandName)
            ? $"#{trendyolBrandId}"
            : trendyolBrandName.Trim();
        UpdatedBy = string.IsNullOrWhiteSpace(updatedBy) ? "system" : updatedBy.Trim();
        UpdatedAtUtc = NormalizeUtc(updatedAtUtc);
        IsActive = true;
    }

    public void Deactivate(string updatedBy, DateTime updatedAtUtc)
    {
        IsActive = false;
        UpdatedBy = string.IsNullOrWhiteSpace(updatedBy) ? "system" : updatedBy.Trim();
        UpdatedAtUtc = NormalizeUtc(updatedAtUtc);
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();
}
