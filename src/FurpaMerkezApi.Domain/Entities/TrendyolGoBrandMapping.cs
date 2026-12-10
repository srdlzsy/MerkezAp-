namespace FurpaMerkezApi.Domain.Entities;

public sealed class TrendyolGoBrandMapping
{
    private TrendyolGoBrandMapping()
    {
        MikroBrandCode = string.Empty;
        TrendyolBrandName = string.Empty;
        UpdatedBy = string.Empty;
    }

    public TrendyolGoBrandMapping(
        Guid id,
        string mikroBrandCode,
        long trendyolBrandId,
        string? trendyolBrandName,
        string updatedBy,
        DateTime updatedAtUtc)
    {
        if (id == Guid.Empty) throw new ArgumentException("Mapping id can not be empty.", nameof(id));
        Id = id;
        MikroBrandCode = string.Empty;
        TrendyolBrandName = string.Empty;
        UpdatedBy = string.Empty;
        CreatedAtUtc = NormalizeUtc(updatedAtUtc);
        Update(mikroBrandCode, trendyolBrandId, trendyolBrandName, updatedBy, updatedAtUtc);
    }

    public Guid Id { get; private set; }
    public string MikroBrandCode { get; private set; } = string.Empty;
    public long TrendyolBrandId { get; private set; }
    public string TrendyolBrandName { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public string UpdatedBy { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public void Update(
        string mikroBrandCode,
        long trendyolBrandId,
        string? trendyolBrandName,
        string updatedBy,
        DateTime updatedAtUtc)
    {
        if (string.IsNullOrWhiteSpace(mikroBrandCode)) throw new ArgumentException("Mikro brand code is required.", nameof(mikroBrandCode));
        if (trendyolBrandId <= 0) throw new ArgumentOutOfRangeException(nameof(trendyolBrandId));

        MikroBrandCode = mikroBrandCode.Trim();
        TrendyolBrandId = trendyolBrandId;
        TrendyolBrandName = trendyolBrandName?.Trim() ?? string.Empty;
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
