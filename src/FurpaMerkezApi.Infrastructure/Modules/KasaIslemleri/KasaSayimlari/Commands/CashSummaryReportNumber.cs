using System.Globalization;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Commands;

internal sealed record CashSummaryReportNumber(int ZReportNo, string? ReportNo, bool HasNumericIdentity)
{
    internal bool Matches(int? existingZReportNo, string? existingReportNo)
    {
        if (ReportNo is not null && string.Equals(ReportNo, existingReportNo?.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        if (!HasNumericIdentity)
            return false;

        return string.IsNullOrWhiteSpace(existingReportNo)
            ? existingZReportNo == ZReportNo
            : existingReportNo.All(char.IsAsciiDigit) &&
              int.TryParse(existingReportNo, NumberStyles.None, CultureInfo.InvariantCulture, out var numeric) &&
              numeric == ZReportNo;
    }

    internal static CashSummaryReportNumber Normalize(int zReportNo, string? reportNo, bool isNewCashRegister)
    {
        if (zReportNo < 0)
            throw new ArgumentException("Z rapor numarasi negatif olamaz.", nameof(zReportNo));

        var normalized = string.IsNullOrWhiteSpace(reportNo) ? null : reportNo.Trim();
        if (normalized is null)
            return new(zReportNo, null, true);

        if (normalized.Length > 40 || normalized.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_' and not '/' and not '.'))
            throw new ArgumentException("Rapor numarasi en fazla 40 karakter; harf, rakam, nokta, tire, alt cizgi veya egik cizgi icerebilir.", nameof(reportNo));

        var isNumeric = normalized.All(char.IsAsciiDigit);
        var fitsNumericField = isNumeric && int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        var numericValue = fitsNumericField ? int.Parse(normalized, CultureInfo.InvariantCulture) : 0;

        if (!isNewCashRegister)
        {
            if (!fitsNumericField || numericValue != zReportNo)
                throw new ArgumentException("Eski kasalarda mevcut sayisal Z rapor numarasi kullanilmalidir.", nameof(reportNo));
            return new(zReportNo, null, true);
        }

        if (zReportNo != numericValue)
            throw new ArgumentException("Z rapor numarasi ile rapor referansi uyusmuyor. Harfli raporda sayisal alan 0 olmalidir.", nameof(zReportNo));

        // Zero is only a legacy-contract placeholder when the full reference is not an int32.
        return new(numericValue, normalized, fitsNumericField);
    }
}
