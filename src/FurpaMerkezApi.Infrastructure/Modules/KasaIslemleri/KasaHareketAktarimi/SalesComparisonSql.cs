namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaHareketAktarimi;

internal static class SalesComparisonSql
{
    internal static readonly string AllBranches = Build(false);
    internal static readonly string SingleBranch = Build(true);

    // Branch and date belong to each source. Payments may have no matching header.
    // Aggregate the lines per invoice before looking up its type, including cross-branch headers.
    private static string Build(bool singleBranch)
    {
        var lineFilter = singleBranch ? "AND TRY_CONVERT(int, line.Sube) = @branchNo" : "";
        var invoiceFilter = singleBranch ? "AND TRY_CONVERT(int, invoice.Sube) = @branchNo" : "";
        var paymentFilter = singleBranch ? "AND TRY_CONVERT(int, payment.Sube) = @branchNo" : "";
        return $"""
            WITH LineTotals AS (
                SELECT line.FaturaGuid, TRY_CONVERT(int, line.Sube) AS BranchNo,
                       SUM(ISNULL(line.NetTutar, 0) + ISNULL(line.KdvTutari, 0)) AS Amount
                FROM dbo.PosFaturaSatirs AS line WITH (READUNCOMMITTED)
                WHERE line.Tarih >= @date AND line.Tarih < @nextDate
                  AND TRY_CONVERT(int, line.Sube) BETWEEN 101 AND 999
                  {lineFilter}
                GROUP BY line.FaturaGuid, TRY_CONVERT(int, line.Sube)
            ),
            MovementTotals AS (
                SELECT line.BranchNo,
                    SUM(CASE WHEN kind.Value = 1 THEN line.Amount ELSE 0 END) AS RetailTransferredAmount,
                    SUM(CASE WHEN kind.Value = 3 THEN line.Amount ELSE 0 END) AS InvoiceTransferredAmount,
                    SUM(CASE WHEN kind.Value = 4 THEN line.Amount ELSE 0 END) AS ExpenseSlipTransferredAmount
                FROM LineTotals AS line
                INNER JOIN dbo.PosFaturas AS invoice WITH (READUNCOMMITTED) ON invoice.FaturaGuid = line.FaturaGuid
                CROSS APPLY (VALUES(TRY_CONVERT(int, invoice.BelgeTuru))) AS kind(Value)
                WHERE kind.Value IN (1, 3, 4)
                GROUP BY line.BranchNo
            ),
            HeaderTotals AS (
                SELECT
                    TRY_CONVERT(int, invoice.Sube) AS BranchNo,
                    SUM(CASE
                        WHEN TRY_CONVERT(int, invoice.BelgeTuru) = 1
                            THEN ISNULL(invoice.Toplam, 0) + ISNULL(invoice.ToplamKdv, 0)
                        ELSE 0
                    END) AS RetailHeaderAmount,
                    SUM(CASE
                        WHEN TRY_CONVERT(int, invoice.BelgeTuru) = 3
                            THEN ISNULL(invoice.Toplam, 0) + ISNULL(invoice.ToplamKdv, 0)
                        ELSE 0
                    END) AS InvoiceHeaderAmount,
                    SUM(CASE
                        WHEN TRY_CONVERT(int, invoice.BelgeTuru) = 4
                            THEN ISNULL(invoice.Toplam, 0) + ISNULL(invoice.ToplamKdv, 0)
                        ELSE 0
                    END) AS ExpenseSlipHeaderAmount
                FROM dbo.PosFaturas AS invoice WITH (READUNCOMMITTED)
                WHERE invoice.Tarih >= @date
                  AND invoice.Tarih < @nextDate
                  AND TRY_CONVERT(int, invoice.Sube) BETWEEN 101 AND 999
                  AND TRY_CONVERT(int, invoice.BelgeTuru) IN (1, 3, 4)
                  {invoiceFilter}
                GROUP BY TRY_CONVERT(int, invoice.Sube)
            ),
            CheckTotals AS (
                SELECT
                    TRY_CONVERT(int, payment.Sube) AS BranchNo,
                    SUM(ISNULL(payment.Tutar, 0)) AS CheckAmount
                FROM dbo.PosFaturaOdemes AS payment WITH (READUNCOMMITTED)
                WHERE payment.Tarih >= @date
                  AND payment.Tarih < @nextDate
                  AND TRY_CONVERT(int, payment.Sube) BETWEEN 101 AND 999
                  AND TRY_CONVERT(int, payment.OdemeTipi) = 4
                  {paymentFilter}
                GROUP BY TRY_CONVERT(int, payment.Sube)
            )
            SELECT
                COALESCE(movement.BranchNo, headerTotal.BranchNo, checkTotal.BranchNo) AS BranchNo,
                ISNULL(movement.RetailTransferredAmount, 0) AS RetailTransferredAmount,
                ISNULL(movement.InvoiceTransferredAmount, 0) AS InvoiceTransferredAmount,
                ISNULL(movement.ExpenseSlipTransferredAmount, 0) AS ExpenseSlipTransferredAmount,
                ISNULL(headerTotal.RetailHeaderAmount, 0) AS RetailHeaderAmount,
                ISNULL(headerTotal.InvoiceHeaderAmount, 0) AS InvoiceHeaderAmount,
                ISNULL(headerTotal.ExpenseSlipHeaderAmount, 0) AS ExpenseSlipHeaderAmount,
                ISNULL(checkTotal.CheckAmount, 0) AS CheckAmount
            FROM MovementTotals AS movement
            FULL OUTER JOIN HeaderTotals AS headerTotal ON headerTotal.BranchNo = movement.BranchNo
            FULL OUTER JOIN CheckTotals AS checkTotal
                ON checkTotal.BranchNo = COALESCE(movement.BranchNo, headerTotal.BranchNo)
            OPTION (RECOMPILE);
            """;
    }
}
