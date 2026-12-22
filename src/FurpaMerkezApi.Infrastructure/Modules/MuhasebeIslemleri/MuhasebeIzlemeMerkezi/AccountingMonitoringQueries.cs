namespace FurpaMerkezApi.Infrastructure.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

internal static class AccountingMonitoringQueries
{
    internal const string CashSummaries = """
        SELECT s.BranchNo, s.PaymentTypeID, COUNT(*) AS [RowCount],
               CONVERT(decimal(18, 2), SUM(ISNULL(s.Amount, 0))) AS TotalAmount
        FROM dbo.Summaries AS s WITH (READUNCOMMITTED)
        WHERE s.SummaryDate >= @startDate AND s.SummaryDate < @nextEndDate
          AND (@warehouseNo IS NULL OR s.BranchNo = @warehouseNo)
        GROUP BY s.BranchNo, s.PaymentTypeID;
        """;

    internal const string PaymentTypes = """
        SELECT PaymentTypeNo, LTRIM(RTRIM(ISNULL(PaymentName, ''))),
               ISNULL(PaymentGenus, 0), LTRIM(RTRIM(ISNULL(AccountCode, '')))
        FROM dbo.PaymentTypes WITH (READUNCOMMITTED);
        """;

    internal const string CurrentAccounts = """
        SELECT LTRIM(RTRIM(c.cha_kod)) AS AccountCode,
               CONVERT(decimal(18, 2), SUM(CASE WHEN c.cha_tip = 1
                   THEN -ISNULL(c.cha_meblag, 0) ELSE ISNULL(c.cha_meblag, 0) END)) AS TotalAmount
        FROM dbo.CARI_HESAP_HAREKETLERI AS c WITH (READUNCOMMITTED)
        WHERE c.cha_tarihi >= @startDate AND c.cha_tarihi < @nextEndDate
          AND ISNULL(c.cha_iptal, 0) = 0
          AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(c.cha_srmrkkodu))) = @warehouseNo)
          AND c.cha_kod IN (SELECT [value] FROM OPENJSON(@accountCodes))
        GROUP BY LTRIM(RTRIM(c.cha_kod));
        """;
}
