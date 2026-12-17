namespace FurpaMerkezApi.Application.Common.Errors;

public sealed class CompanyReceivingWarehouseRouteException : ArgumentException
{
    public CompanyReceivingWarehouseRouteException(
        int receivingWarehouseNo,
        IEnumerable<CompanyReceivingWarehouseRouteViolation> violations)
        : base(BuildMessage(receivingWarehouseNo, violations))
    {
        ReceivingWarehouseNo = receivingWarehouseNo;
        Violations = Normalize(violations);
    }

    public int ReceivingWarehouseNo { get; }

    public IReadOnlyList<CompanyReceivingWarehouseRouteViolation> Violations { get; }

    private static string BuildMessage(
        int receivingWarehouseNo,
        IEnumerable<CompanyReceivingWarehouseRouteViolation> violations)
    {
        var normalized = Normalize(violations);
        var products = normalized
            .Take(5)
            .Select(item =>
                $"{item.StockCode} - {item.StockName} (Model {item.ModelCode}; kaynak {item.SourceWarehouseLabel})")
            .ToArray();
        var remaining = normalized.Count - products.Length;
        var suffix = remaining > 0 ? $" (+{remaining} urun)" : string.Empty;

        return $"Firma mal kabul durduruldu. Depo {receivingWarehouseNo} yerine kaynak depoya yonlendirilmesi gereken " +
               $"urunler var: {string.Join(", ", products)}{suffix}. Mikro'ya evrak yazilmadi. " +
               "Bu urunleri normal kabul etmeyin. Irsaliye miktarini girip fiili kabulu 0 yapin ve otomatik iadeyi acik tutun; " +
               "veya urunleri kaynak depoya kabul edip subeye depolar arasi sevk ile gonderin.";
    }

    private static IReadOnlyList<CompanyReceivingWarehouseRouteViolation> Normalize(
        IEnumerable<CompanyReceivingWarehouseRouteViolation> violations) =>
        violations
            .Where(item => !string.IsNullOrWhiteSpace(item.StockCode))
            .GroupBy(item => item.StockCode.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .OrderBy(item => item.StockCode, StringComparer.OrdinalIgnoreCase)
            .ToArray();
}

public sealed record CompanyReceivingWarehouseRouteViolation(
    string StockCode,
    string StockName,
    string ModelCode,
    string SourceWarehouseLabel);
