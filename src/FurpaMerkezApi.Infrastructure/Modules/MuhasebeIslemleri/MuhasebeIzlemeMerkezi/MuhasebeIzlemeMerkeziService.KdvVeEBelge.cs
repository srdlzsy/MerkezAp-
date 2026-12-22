using System.Data;
using FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using Microsoft.Data.SqlClient;

namespace FurpaMerkezApi.Infrastructure.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

public sealed partial class MuhasebeIzlemeMerkeziService
{
    public async Task<KdvMatrahMutabakatDto> GetKdvMatrahMutabakatAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = ValidateDateRange(request.StartDate, request.EndDate);
        var nextEndDate = endDate.AddDays(1);

        var zVatTask = CaptureAsync(
            "Z Raporu KDV",
            () => LoadZReportVatByRateAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var stockVatTask = CaptureAsync(
            "Mikro Stok KDV",
            () => LoadMikroStockVatByRateAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var journalVatTask = CaptureAsync(
            "Muhasebe 600/391/191",
            () => LoadJournalVatSubAccountsAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));

        await Task.WhenAll(zVatTask, stockVatTask, journalVatTask);

        var zVatResult = await zVatTask;
        var stockVatResult = await stockVatTask;
        var journalVatResult = await journalVatTask;

        var warnings = new[] { zVatResult.Error, stockVatResult.Error, journalVatResult.Error }
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => w!)
            .ToArray();

        var zByRate = (zVatResult.Value ?? []).ToDictionary(r => r.TaxRate);
        var stockByRate = (stockVatResult.Value ?? []).ToDictionary(r => r.TaxRate);
        var subAccountsRaw = journalVatResult.Value ?? [];

        var subAccountRows = subAccountsRaw.Select(row =>
        {
            var groupType = row.AccountCode.Length >= 3 ? row.AccountCode[..3] : row.AccountCode;
            var netAmount = groupType == "191"
                ? row.DebitTotal - row.CreditTotal
                : row.CreditTotal - row.DebitTotal;
            var (isNonStandard, note) = EvaluateVatAccountCode(row.AccountCode, groupType);
            return new KdvAltHesapRowDto(
                row.AccountCode,
                groupType,
                row.LineCount,
                row.DebitTotal,
                row.CreditTotal,
                netAmount,
                isNonStandard,
                note);
        })
        .OrderBy(r => r.GroupType)
        .ThenBy(r => r.AccountCode, StringComparer.OrdinalIgnoreCase)
        .ToArray();

        // Include standard rates plus any dynamic rate appearing in ZReport, Mikro fn_hs_vergi_oran_listesi, or 600/391 accounts.
        var rates = new[] { 0, 1, 10, 20 }
            .Concat(zByRate.Keys)
            .Concat(stockByRate.Keys)
            .Concat(subAccountRows
                .Where(a => a.GroupType is "600" or "391")
                .Select(a => TryExtractVatRateFromAccountCode(a.AccountCode))
                .Where(r => r.HasValue)
                .Select(r => r!.Value))
            .Distinct()
            .OrderBy(r => r)
            .ToArray();

        var rateComparisons = new List<KdvOranKarsilastirmaRowDto>(rates.Length);

        foreach (var rate in rates)
        {
            zByRate.TryGetValue(rate, out var z);
            stockByRate.TryGetValue(rate, out var stock);

            var journal600 = subAccountRows
                .Where(a => a.GroupType == "600" && TryExtractVatRateFromAccountCode(a.AccountCode) == rate)
                .Sum(a => a.NetAmount);
            var journal391 = subAccountRows
                .Where(a => a.GroupType == "391" && TryExtractVatRateFromAccountCode(a.AccountCode) == rate)
                .Sum(a => a.NetAmount);

            var zNet = z?.NetAmount ?? 0m;
            var zTax = z?.TaxAmount ?? 0m;
            var sNet = stock?.NetAmount ?? 0m;
            var sTax = stock?.TaxAmount ?? 0m;
            var expected391 = Math.Round(journal600 * rate / 100m, 2, MidpointRounding.AwayFromZero);

            var zToMikroDiff = zTax - sTax;
            var mikroToJournalDiff = sTax - journal391;
            var matrahTo391Diff = journal391 - expected391;

            var (status, issue) = EvaluateVatComparison(rate, zNet, zTax, sNet, sTax, journal600, journal391,
                zVatResult.Error is null && stockVatResult.Error is null && journalVatResult.Error is null);

            rateComparisons.Add(new KdvOranKarsilastirmaRowDto(
                rate,
                zNet,
                zTax,
                sNet,
                sTax,
                journal600,
                journal391,
                expected391,
                zToMikroDiff,
                mikroToJournalDiff,
                matrahTo391Diff,
                status,
                issue));
        }

        var journal600Total = subAccountRows.Where(a => a.GroupType == "600").Sum(a => a.NetAmount);
        var journal391Total = subAccountRows.Where(a => a.GroupType == "391").Sum(a => a.NetAmount);
        var journal191Total = subAccountRows.Where(a => a.GroupType == "191").Sum(a => a.NetAmount);
        var fragmentedCount = subAccountRows.Count(a => a.IsNonStandardCode);
        var maxTaxDiff = rateComparisons.Count > 0
            ? rateComparisons.Max(r => Math.Max(Math.Abs(r.ZToMikroTaxDiff), Math.Max(Math.Abs(r.MikroToJournalTaxDiff), Math.Abs(r.MatrahTo391Diff))))
            : 0m;
        var anomalyCount = rateComparisons.Count(r => r.Status is MonitoringStatus.Warning or MonitoringStatus.Critical) + fragmentedCount;

        var summary = new KdvMatrahSummaryDto(
            rateComparisons.Sum(r => r.ZReportNetAmount),
            rateComparisons.Sum(r => r.ZReportTaxAmount),
            rateComparisons.Sum(r => r.MikroStockNetAmount),
            rateComparisons.Sum(r => r.MikroStockTaxAmount),
            journal600Total,
            journal391Total,
            journal191Total,
            journal391Total - journal191Total,
            maxTaxDiff,
            fragmentedCount,
            anomalyCount);

        return new KdvMatrahMutabakatDto(
            startDate,
            endDate,
            DateTime.UtcNow,
            request.WarehouseNo,
            warnings,
            summary,
            rateComparisons,
            subAccountRows,
            zVatResult.Error is null && stockVatResult.Error is null && journalVatResult.Error is null);
    }

    public async Task<EBelgeButunlukDto> GetEBelgeButunlukAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = ValidateDateRange(request.StartDate, request.EndDate);
        var nextEndDate = endDate.AddDays(1);

        var inboxTask = CaptureAsync(
            "Uyumsoft Gelen E-Fatura",
            () => LoadAuthInboxInvoicesAsync(startDate, nextEndDate, cancellationToken));
        var mikroUpperBound = nextEndDate.AddDays(45);
        var todayPlusOne = DateTime.Today.AddDays(1);
        if (todayPlusOne > mikroUpperBound && (todayPlusOne - nextEndDate).TotalDays <= 90)
        {
            mikroUpperBound = todayPlusOne;
        }

        var mikroPurchaseTask = CaptureAsync(
            "Mikro Alis Faturalari",
            () => LoadMikroIncomingInvoiceIndexAsync(startDate.AddDays(-15), mikroUpperBound, cancellationToken));
        var outgoingTask = CaptureAsync(
            "Mikro Giden E-Fatura",
            () => LoadMikroOutgoingEInvoiceStatsAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var authEDespatchTask = CaptureAsync(
            "E-Irsaliye Gonderim Durumu",
            () => LoadAuthEDespatchIssuesAsync(startDate, nextEndDate, cancellationToken));
        var mikroEmptyDespatchTask = CaptureAsync(
            "Mikro Bos E-Irsaliye Belge No",
            () => LoadMikroEmptyDespatchNoIssuesAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));

        await Task.WhenAll(inboxTask, mikroPurchaseTask, outgoingTask, authEDespatchTask, mikroEmptyDespatchTask);

        var inboxResult = await inboxTask;
        var mikroIndexResult = await mikroPurchaseTask;
        var outgoingResult = await outgoingTask;
        var authEDespatchResult = await authEDespatchTask;
        var mikroEmptyResult = await mikroEmptyDespatchTask;

        var warnings = new[]
            {
                inboxResult.Error,
                mikroIndexResult.Error,
                outgoingResult.Error,
                authEDespatchResult.Error,
                mikroEmptyResult.Error
            }
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => w!)
            .Concat(request.WarehouseNo.HasValue
                ? ["Uyumsoft gelen fatura ve Auth DB e-irsaliye kayitlarinda depo alani bulunmadigi icin bu iki kaynak tum depolari kapsar."]
                : [])
            .ToArray();

        var inboxRows = inboxResult.Value ?? [];
        var mikroIndex = mikroIndexResult.Value ?? MikroIncomingInvoiceIndex.Empty;

        var inboxIssues = new List<EBelgeGelenFaturaIssueDto>();
        var allInboxItems = new List<EBelgeGelenFaturaItemDto>(inboxRows.Count);
        var inboxMatched = 0;
        var inboxMatchedAmount = 0m;
        var inboxMissing = 0;
        var inboxMismatch = 0;
        var inboxMissingAmount = 0m;

        foreach (var inv in inboxRows)
        {
            if (mikroIndexResult.Error is not null)
            {
                allInboxItems.Add(new EBelgeGelenFaturaItemDto(
                    inv.InvoiceId, inv.Uuid, inv.InvoiceDate, inv.CustomerTitle, inv.CustomerVkn,
                    inv.InvoiceTotal, 0m, 0m, inv.IsProcessed, false, string.Empty, null,
                    "SourceUnavailable", MonitoringStatus.SourceUnavailable,
                    "Mikro kaynagi okunamadi; faturanin kayitli olup olmadigi kontrol edilemedi."));
                continue;
            }
            var matched = mikroIndex.FindMatch(inv);
            if (matched is null)
            {
                inboxMissing++;
                inboxMissingAmount += inv.InvoiceTotal;
                var category = inv.IsProcessed ? "ProcessedMissingInMikro" : "Unprocessed";
                var status = inv.IsProcessed ? MonitoringStatus.Critical : MonitoringStatus.Warning;
                var issueText = inv.IsProcessed
                    ? "Uyumsoft'ta islendi isaretli ancak Mikro alis/hizmet faturalari icinde eslesen evrak bulunamadi."
                    : "Gelen e-fatura henuz Mikro'ya islenmemis.";

                inboxIssues.Add(new EBelgeGelenFaturaIssueDto(
                    inv.InvoiceId,
                    inv.Uuid,
                    inv.InvoiceDate,
                    inv.CustomerTitle,
                    inv.CustomerVkn,
                    inv.InvoiceTotal,
                    0m,
                    status,
                    issueText));

                allInboxItems.Add(new EBelgeGelenFaturaItemDto(
                    inv.InvoiceId,
                    inv.Uuid,
                    inv.InvoiceDate,
                    inv.CustomerTitle,
                    inv.CustomerVkn,
                    inv.InvoiceTotal,
                    0m,
                    inv.InvoiceTotal,
                    inv.IsProcessed,
                    false,
                    string.Empty,
                    null,
                    category,
                    status,
                    issueText));
            }
            else if (Math.Abs(inv.InvoiceTotal - matched.TotalAmount) > 1m)
            {
                inboxMismatch++;
                var diff = inv.InvoiceTotal - matched.TotalAmount;
                var issueText = $"Uyumsoft tutari ({inv.InvoiceTotal:N2}) ile Mikro evrak ({matched.DocumentNo}: {matched.TotalAmount:N2}) arasinda {diff:N2} TL fark var.";

                inboxIssues.Add(new EBelgeGelenFaturaIssueDto(
                    inv.InvoiceId,
                    inv.Uuid,
                    inv.InvoiceDate,
                    inv.CustomerTitle,
                    inv.CustomerVkn,
                    inv.InvoiceTotal,
                    matched.TotalAmount,
                    MonitoringStatus.Warning,
                    issueText));

                allInboxItems.Add(new EBelgeGelenFaturaItemDto(
                    inv.InvoiceId,
                    inv.Uuid,
                    inv.InvoiceDate,
                    inv.CustomerTitle,
                    inv.CustomerVkn,
                    inv.InvoiceTotal,
                    matched.TotalAmount,
                    diff,
                    inv.IsProcessed,
                    true,
                    matched.DocumentNo,
                    matched.DocumentDate,
                    "AmountMismatch",
                    MonitoringStatus.Warning,
                    issueText));
            }
            else
            {
                inboxMatched++;
                inboxMatchedAmount += inv.InvoiceTotal;
                allInboxItems.Add(new EBelgeGelenFaturaItemDto(
                    inv.InvoiceId,
                    inv.Uuid,
                    inv.InvoiceDate,
                    inv.CustomerTitle,
                    inv.CustomerVkn,
                    inv.InvoiceTotal,
                    matched.TotalAmount,
                    inv.InvoiceTotal - matched.TotalAmount,
                    inv.IsProcessed,
                    true,
                    matched.DocumentNo,
                    matched.DocumentDate,
                    "Matched",
                    MonitoringStatus.Completed,
                    $"Mikro'ya islenmis ({matched.DocumentNo})."));
            }
        }

        // Balance displayed inbox items so both issues (up to 300) and matched invoices (up to 300) are always inspectable in UI.
        var prioritizedInboxItems = allInboxItems
            .Where(i => i.MatchCategory != "Matched")
            .OrderByDescending(i => i.UyumsoftTotal)
            .Take(300)
            .Concat(allInboxItems
                .Where(i => i.MatchCategory == "Matched")
                .OrderByDescending(i => i.InvoiceDate)
                .ThenByDescending(i => i.UyumsoftTotal)
                .Take(300))
            .ToArray();

        var outgoingStats = outgoingResult.Value ?? new OutgoingEInvoiceSnapshot(0, 0, []);
        var authDespatchRows = authEDespatchResult.Value ?? [];
        var mikroEmptyStats = mikroEmptyResult.Value ?? new MikroEmptyDespatchSnapshot(0, []);
        var allDespatchIssues = authDespatchRows.Concat(mikroEmptyStats.Items).ToArray();

        var summary = new EBelgeButunlukSummaryDto(
            inboxRows.Count,
            inboxMatched,
            inboxMatchedAmount,
            inboxMissing,
            inboxMismatch,
            inboxMissingAmount,
            outgoingStats.TotalCount,
            outgoingStats.MissingUuidCount,
            authDespatchRows.Count(r => r.SubmissionStatus.Equals("Pending", StringComparison.OrdinalIgnoreCase)
                                        || r.SubmissionStatus.Equals("PendingMetadata", StringComparison.OrdinalIgnoreCase)),
            authDespatchRows.Count(r => r.SubmissionStatus.Equals("Unknown", StringComparison.OrdinalIgnoreCase)),
            authDespatchRows.Count(r => r.SubmissionStatus.Equals("NeedsReview", StringComparison.OrdinalIgnoreCase)),
            mikroEmptyStats.TotalCount);

        return new EBelgeButunlukDto(
            startDate,
            endDate,
            DateTime.UtcNow,
            request.WarehouseNo,
            warnings,
            summary,
            inboxIssues.OrderByDescending(i => i.UyumsoftTotal).Take(250).ToArray(),
            prioritizedInboxItems,
            outgoingStats.Issues.Take(250).ToArray(),
            allDespatchIssues.Take(250).ToArray(),
            inboxResult.Error is null && mikroIndexResult.Error is null && outgoingResult.Error is null
                && authEDespatchResult.Error is null && mikroEmptyResult.Error is null);
    }

    private async Task<IReadOnlyList<VatRateRow>> LoadZReportVatByRateAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                ISNULL(d.TaxRate, 0) AS TaxRate,
                CONVERT(decimal(18, 2), SUM(ISNULL(d.BillTotal, 0) - ISNULL(d.BillTaxTotal, 0))) AS NetAmount,
                CONVERT(decimal(18, 2), SUM(ISNULL(d.BillTaxTotal, 0))) AS TaxAmount
            FROM dbo.ZReportDetails AS d WITH (READUNCOMMITTED)
            INNER JOIN dbo.ZReportTotals AS t WITH (READUNCOMMITTED)
                ON t.TotalId = d.TotalId
            INNER JOIN dbo.CashRegisterBranches AS b WITH (READUNCOMMITTED)
                ON b.CashRegisterNo = t.CashRegisterNo
            WHERE t.[Date] >= @startDate
              AND t.[Date] < @nextEndDate
              AND (@warehouseNo IS NULL OR b.BranchNo = @warehouseNo)
            GROUP BY ISNULL(d.TaxRate, 0);
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var rows = new List<VatRateRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new VatRateRow(reader.GetInt32(0), reader.GetDecimal(1), reader.GetDecimal(2)));
        }
        return rows;
    }

    private async Task<IReadOnlyList<VatRateRow>> LoadMikroStockVatByRateAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        // Pre-aggregate by pointer first so fn_hs_vergi_oran_listesi() is joined only once per pointer (~10 rows) instead of per movement line.
        const string sql = """
            WITH StockByPointer AS
            (
                SELECT
                    ISNULL(sth_vergi_pntr, 0) AS PointerNo,
                    SUM(
                        CASE WHEN ISNULL(sth_normal_iade, 0) = 1 THEN -1 ELSE 1 END *
                        (ISNULL(sth_tutar, 0)
                         - ISNULL(sth_iskonto1, 0) - ISNULL(sth_iskonto2, 0) - ISNULL(sth_iskonto3, 0)
                         - ISNULL(sth_iskonto4, 0) - ISNULL(sth_iskonto5, 0) - ISNULL(sth_iskonto6, 0))
                    ) AS NetAmount,
                    SUM(
                        CASE WHEN ISNULL(sth_normal_iade, 0) = 1 THEN -1 ELSE 1 END * ISNULL(sth_vergi, 0)
                    ) AS TaxAmount
                FROM dbo.STOK_HAREKETLERI WITH (READUNCOMMITTED)
                WHERE sth_tarih >= @startDate
                  AND sth_tarih < @nextEndDate
                  AND sth_evraktip = 4
                  AND (@warehouseNo IS NULL OR sth_cikis_depo_no = @warehouseNo)
                GROUP BY ISNULL(sth_vergi_pntr, 0)
            )
            SELECT
                CONVERT(int, ISNULL(tax.Rate, 0)) AS TaxRate,
                CONVERT(decimal(18, 2), SUM(s.NetAmount)) AS NetAmount,
                CONVERT(decimal(18, 2), SUM(s.TaxAmount)) AS TaxAmount
            FROM StockByPointer AS s
            LEFT JOIN dbo.fn_hs_vergi_oran_listesi() AS tax
                ON tax.DepartmentNo = s.PointerNo
            GROUP BY CONVERT(int, ISNULL(tax.Rate, 0));
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var rows = new List<VatRateRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new VatRateRow(reader.GetInt32(0), reader.GetDecimal(1), reader.GetDecimal(2)));
        }
        return rows;
    }

    private async Task<IReadOnlyList<JournalVatSubAccountRaw>> LoadJournalVatSubAccountsAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                LTRIM(RTRIM(fis_hesap_kod)) AS AccountCode,
                COUNT(*) AS LineCount,
                CONVERT(decimal(18, 2), SUM(CASE WHEN fis_meblag0 > 0 THEN fis_meblag0 ELSE 0 END)) AS DebitTotal,
                CONVERT(decimal(18, 2), SUM(CASE WHEN fis_meblag0 < 0 THEN -fis_meblag0 ELSE 0 END)) AS CreditTotal
            FROM dbo.MUHASEBE_FISLERI WITH (READUNCOMMITTED)
            WHERE fis_tarih >= @startDate
              AND fis_tarih < @nextEndDate
              AND (fis_hesap_kod LIKE '600%' OR fis_hesap_kod LIKE '391%' OR fis_hesap_kod LIKE '191%')
              AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu))) = @warehouseNo)
            GROUP BY LTRIM(RTRIM(fis_hesap_kod));
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var rows = new List<JournalVatSubAccountRaw>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new JournalVatSubAccountRaw(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetDecimal(2),
                reader.GetDecimal(3)));
        }
        return rows;
    }

    private async Task<IReadOnlyList<AuthInboxInvoiceRaw>> LoadAuthInboxInvoicesAsync(
        DateTime startDate,
        DateTime nextEndDate,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                ISNULL(invoice_id, '') AS InvoiceId,
                LTRIM(RTRIM(ISNULL(document_id, ''))) AS Uuid,
                invoice_date,
                ISNULL(customer_title, '') AS CustomerTitle,
                ISNULL(customer_tckn_vkn, '') AS CustomerVkn,
                CONVERT(decimal(18, 2), ISNULL(invoice_total, 0)) AS InvoiceTotal,
                CAST(ISNULL(is_processed, 0) AS bit) AS IsProcessed
            FROM dbo.uyumsoft_inbox_invoices WITH (READUNCOMMITTED)
            WHERE invoice_date >= @startDate
              AND invoice_date < @nextEndDate
            ORDER BY invoice_date DESC;
            """;

        await using var connection = CreateAuthConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);

        var rows = new List<AuthInboxInvoiceRaw>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new AuthInboxInvoiceRaw(
                reader.GetString(0).Trim(),
                reader.GetString(1).Trim(),
                reader.IsDBNull(2) ? null : reader.GetDateTime(2),
                reader.GetString(3).Trim(),
                reader.GetString(4).Trim(),
                reader.GetDecimal(5),
                reader.GetBoolean(6)));
        }
        return rows;
    }

    private async Task<MikroIncomingInvoiceIndex> LoadMikroIncomingInvoiceIndexAsync(
        DateTime startDate,
        DateTime nextEndDate,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                LTRIM(RTRIM(ISNULL(c.cha_evrakno_seri, ''))) AS DocumentSerie,
                ISNULL(c.cha_evrakno_sira, 0) AS DocumentOrderNo,
                LTRIM(RTRIM(ISNULL(c.cha_belge_no, ''))) AS DocumentNo,
                LTRIM(RTRIM(ISNULL(c.cha_uuid, ''))) AS Uuid,
                LTRIM(RTRIM(ISNULL(h.cari_vdaire_no, ''))) AS CustomerVkn,
                CONVERT(decimal(18, 2), SUM(ISNULL(c.cha_meblag, 0))) AS TotalAmount,
                MIN(CAST(c.cha_tarihi AS date)) AS DocumentDate
            FROM dbo.CARI_HESAP_HAREKETLERI AS c WITH (READUNCOMMITTED)
            LEFT JOIN dbo.CARI_HESAPLAR AS h WITH (READUNCOMMITTED)
                ON h.cari_kod = c.cha_kod
            WHERE c.cha_tarihi >= @startDate
              AND c.cha_tarihi < @nextEndDate
              AND c.cha_evrak_tip IN (0, 61)
              AND ISNULL(c.cha_iptal, 0) = 0
            GROUP BY
                LTRIM(RTRIM(ISNULL(c.cha_evrakno_seri, ''))),
                ISNULL(c.cha_evrakno_sira, 0),
                LTRIM(RTRIM(ISNULL(c.cha_belge_no, ''))),
                LTRIM(RTRIM(ISNULL(c.cha_uuid, ''))),
                LTRIM(RTRIM(ISNULL(h.cari_vdaire_no, '')));
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);

        var index = new MikroIncomingInvoiceIndex();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            index.Add(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetDecimal(5),
                reader.IsDBNull(6) ? null : reader.GetDateTime(6));
        }
        return index;
    }

    private async Task<OutgoingEInvoiceSnapshot> LoadMikroOutgoingEInvoiceStatsAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string countSql = """
            SELECT
                COUNT(*) AS TotalCount,
                ISNULL(SUM(CASE WHEN cha_uuid IS NULL OR LTRIM(RTRIM(cha_uuid)) = '' THEN 1 ELSE 0 END), 0) AS MissingUuidCount
            FROM dbo.CARI_HESAP_HAREKETLERI WITH (READUNCOMMITTED)
            WHERE cha_tarihi >= @startDate
              AND cha_tarihi < @nextEndDate
              AND cha_evrak_tip = 63
              AND cha_e_islem_turu = 1
              AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(cha_srmrkkodu))) = @warehouseNo);
            """;

        const string issuesSql = """
            SELECT TOP 250
                CAST(cha_tarihi AS date) AS InvoiceDate,
                LTRIM(RTRIM(ISNULL(cha_evrakno_seri, ''))) AS DocumentSerie,
                ISNULL(cha_evrakno_sira, 0) AS DocumentOrderNo,
                LTRIM(RTRIM(ISNULL(cha_belge_no, ''))) AS DocumentNo,
                LTRIM(RTRIM(ISNULL(cha_kod, ''))) AS CustomerCode,
                CONVERT(decimal(18, 2), ISNULL(cha_meblag, 0)) AS Amount,
                LTRIM(RTRIM(ISNULL(cha_uuid, ''))) AS Uuid
            FROM dbo.CARI_HESAP_HAREKETLERI WITH (READUNCOMMITTED)
            WHERE cha_tarihi >= @startDate
              AND cha_tarihi < @nextEndDate
              AND cha_evrak_tip = 63
              AND cha_e_islem_turu = 1
              AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(cha_srmrkkodu))) = @warehouseNo)
              AND (cha_uuid IS NULL OR LTRIM(RTRIM(cha_uuid)) = '' OR cha_belge_no IS NULL OR LTRIM(RTRIM(cha_belge_no)) = '')
            ORDER BY cha_tarihi DESC, cha_evrakno_sira DESC;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);

        int totalCount = 0, missingUuidCount = 0;
        await using (var countCmd = new SqlCommand(countSql, connection) { CommandTimeout = GetCommandTimeoutSeconds() })
        {
            countCmd.Parameters.AddWithValue("@startDate", startDate);
            countCmd.Parameters.AddWithValue("@nextEndDate", nextEndDate);
            countCmd.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;
            await using var r = await countCmd.ExecuteReaderAsync(cancellationToken);
            if (await r.ReadAsync(cancellationToken))
            {
                totalCount = r.GetInt32(0);
                missingUuidCount = r.GetInt32(1);
            }
        }

        var issues = new List<EBelgeGidenFaturaIssueDto>();
        await using (var cmd = new SqlCommand(issuesSql, connection) { CommandTimeout = GetCommandTimeoutSeconds() })
        {
            cmd.Parameters.AddWithValue("@startDate", startDate);
            cmd.Parameters.AddWithValue("@nextEndDate", nextEndDate);
            cmd.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var docNo = reader.GetString(3);
                var uuid = reader.GetString(6);
                var issueText = string.IsNullOrWhiteSpace(uuid)
                    ? "Giden e-fatura UUID alani bos (Uyumsoft'a iletilmemis olabilir)."
                    : "Giden e-fatura belge numarasi (cha_belge_no) bos.";
                issues.Add(new EBelgeGidenFaturaIssueDto(
                    reader.GetDateTime(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    docNo,
                    reader.GetString(4),
                    reader.GetDecimal(5),
                    uuid,
                    string.IsNullOrWhiteSpace(uuid) ? MonitoringStatus.Critical : MonitoringStatus.Warning,
                    issueText));
            }
        }

        return new OutgoingEInvoiceSnapshot(totalCount, missingUuidCount, issues);
    }

    private async Task<IReadOnlyList<EBelgeIrsaliyeIssueDto>> LoadAuthEDespatchIssuesAsync(
        DateTime startDate,
        DateTime nextEndDate,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                ISNULL(document_key, '') AS DocumentKey,
                ISNULL(document_no, '') AS DocumentNo,
                ISNULL(uuid, '') AS Uuid,
                ISNULL(status, '') AS SubmissionStatus,
                ISNULL(attempt_count, 0) AS AttemptCount,
                created_at_utc,
                ISNULL(last_error, '') AS LastError
            FROM dbo.edespatch_submissions WITH (READUNCOMMITTED)
            WHERE status <> 'Completed'
              AND created_at_utc >= @startDateUtc
              AND created_at_utc < @nextEndDateUtc
            ORDER BY created_at_utc DESC;
            """;

        await using var connection = CreateAuthConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.Add("@startDateUtc", SqlDbType.DateTime2).Value = ToTurkeyUtc(startDate);
        command.Parameters.Add("@nextEndDateUtc", SqlDbType.DateTime2).Value = ToTurkeyUtc(nextEndDate);

        var rows = new List<EBelgeIrsaliyeIssueDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var subStatus = reader.GetString(3);
            var severity = subStatus.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
                           || subStatus.Equals("NeedsReview", StringComparison.OrdinalIgnoreCase)
                ? MonitoringStatus.Critical
                : MonitoringStatus.Warning;
            rows.Add(new EBelgeIrsaliyeIssueDto(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                subStatus,
                reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetDateTime(5),
                reader.GetString(6),
                severity,
                "AuthDb"));
        }
        return rows;
    }

    private async Task<MikroEmptyDespatchSnapshot> LoadMikroEmptyDespatchNoIssuesAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                COUNT(*) AS TotalCount
            FROM
            (
                SELECT sth_evrakno_seri, sth_evrakno_sira
                FROM dbo.STOK_HAREKETLERI WITH (READUNCOMMITTED)
                WHERE sth_tarih >= @startDate
                  AND sth_tarih < @nextEndDate
                  AND sth_evraktip = 1
                  AND sth_normal_iade = 1
                  AND (sth_belge_no IS NULL OR LTRIM(RTRIM(sth_belge_no)) = '')
                  AND (@warehouseNo IS NULL OR sth_cikis_depo_no = @warehouseNo)
                GROUP BY sth_evrakno_seri, sth_evrakno_sira
            ) AS GroupedDocs;

            SELECT TOP 250
                CONCAT(LTRIM(RTRIM(ISNULL(sth_evrakno_seri, ''))), '/', sth_evrakno_sira) AS DocKey,
                MIN(CAST(sth_tarih AS date)) AS DocDate,
                COUNT(*) AS LineCount
            FROM dbo.STOK_HAREKETLERI WITH (READUNCOMMITTED)
            WHERE sth_tarih >= @startDate
              AND sth_tarih < @nextEndDate
              AND sth_evraktip = 1
              AND sth_normal_iade = 1
              AND (sth_belge_no IS NULL OR LTRIM(RTRIM(sth_belge_no)) = '')
              AND (@warehouseNo IS NULL OR sth_cikis_depo_no = @warehouseNo)
            GROUP BY sth_evrakno_seri, sth_evrakno_sira
            ORDER BY MIN(CAST(sth_tarih AS date)) DESC;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var totalCount = 0;
        var rows = new List<EBelgeIrsaliyeIssueDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            totalCount = reader.GetInt32(0);
        }
        if (await reader.NextResultAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(new EBelgeIrsaliyeIssueDto(
                    reader.GetString(0),
                    string.Empty,
                    string.Empty,
                    "BelgeNoBos",
                    reader.GetInt32(2),
                    reader.GetDateTime(1),
                    "Firma iade irsaliyesinde Mikro sth_belge_no (e-irsaliye no) bos.",
                    MonitoringStatus.Warning,
                    "MikroDb"));
            }
        }
        return new MikroEmptyDespatchSnapshot(totalCount, rows);
    }

    private static int? TryExtractVatRateFromAccountCode(string accountCode)
    {
        var lastSegment = accountCode.Split('.').LastOrDefault()?.Trim() ?? string.Empty;
        return int.TryParse(lastSegment, out var rate) && rate is >= 0 and <= 100
            ? rate
            : null;
    }

    private static DateTime ToTurkeyUtc(DateTime localDate) =>
        new DateTimeOffset(DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified), TimeSpan.FromHours(3)).UtcDateTime;

    private static (bool IsNonStandard, string Note) EvaluateVatAccountCode(string accountCode, string groupType)
    {
        var parts = accountCode.Split('.');
        var last = parts.LastOrDefault() ?? string.Empty;
        if (groupType == "600" && parts.Length == 2 && last.Length == 2 && last is "01" or "10" or "20" or "00")
        {
            return (true, $"Standart 3 haneli 600.0xx yerine 2 haneli '{accountCode}' alt hesabi kullanilmis (kod parcalanmasi).");
        }
        if (groupType == "391" && parts.Length >= 2 && last.Length == 2 && last is "01" or "10" or "20")
        {
            return (true, $"Standart 3 haneli 391.xx.0xx yerine 2 haneli '{accountCode}' alt hesabi kullanilmis.");
        }
        return (false, string.Empty);
    }

    private sealed record VatRateRow(int TaxRate, decimal NetAmount, decimal TaxAmount);

    private sealed record JournalVatSubAccountRaw(string AccountCode, int LineCount, decimal DebitTotal, decimal CreditTotal);

    internal sealed record AuthInboxInvoiceRaw(
        string InvoiceId,
        string Uuid,
        DateTime? InvoiceDate,
        string CustomerTitle,
        string CustomerVkn,
        decimal InvoiceTotal,
        bool IsProcessed);

    internal sealed record MikroMatchedInvoice(string DocumentNo, decimal TotalAmount, DateTime? DocumentDate,
        string CustomerVkn, string Uuid, string DocumentKey);

    internal sealed class MikroIncomingInvoiceIndex
    {
        public static readonly MikroIncomingInvoiceIndex Empty = new();

        private readonly Dictionary<string, MikroMatchedInvoice> _byUuid = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MikroMatchedInvoice> _byDocumentNo = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MikroMatchedInvoice> _byDocumentNoAndVkn = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MikroMatchedInvoice> _byPrefixVknOrder = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MikroMatchedInvoice> _byExactSerieOrder = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousUuids = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousDocumentNos = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousDocumentNoAndVknKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousPrefixVknOrderKeys = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ambiguousExactSerieOrders = new(StringComparer.OrdinalIgnoreCase);

        public void Add(
            string serie,
            int orderNo,
            string belgeNo,
            string uuid,
            string customerVkn,
            decimal totalAmount,
            DateTime? documentDate)
        {
            var docLabel = !string.IsNullOrWhiteSpace(belgeNo)
                ? belgeNo
                : orderNo > 0 ? $"{serie}/{orderNo}" : serie;
            var entry = new MikroMatchedInvoice(docLabel, totalAmount, documentDate, customerVkn.Trim(), uuid.Trim(), $"{serie}|{orderNo}");

            if (!string.IsNullOrWhiteSpace(uuid))
            {
                AddUnique(_byUuid, _ambiguousUuids, uuid, entry);
            }
            if (!string.IsNullOrWhiteSpace(belgeNo))
            {
                AddUnique(_byDocumentNo, _ambiguousDocumentNos, belgeNo, entry);
                if (!string.IsNullOrWhiteSpace(customerVkn))
                {
                    AddUnique(
                        _byDocumentNoAndVkn,
                        _ambiguousDocumentNoAndVknKeys,
                        $"{belgeNo}|{customerVkn}",
                        entry);
                }
            }
            if (!string.IsNullOrWhiteSpace(serie) && orderNo > 0)
            {
                AddUnique(
                    _byExactSerieOrder,
                    _ambiguousExactSerieOrders,
                    $"{serie}|{orderNo}",
                    entry);
                var prefix5 = serie.Length >= 5 ? serie[..5] : serie;
                if (!string.IsNullOrWhiteSpace(customerVkn))
                {
                    AddUnique(
                        _byPrefixVknOrder,
                        _ambiguousPrefixVknOrderKeys,
                        $"{prefix5}|{customerVkn}|{orderNo}",
                        entry);
                }
            }
        }

        public MikroMatchedInvoice? FindMatch(AuthInboxInvoiceRaw inv)
        {
            if (!string.IsNullOrWhiteSpace(inv.Uuid) && _byUuid.TryGetValue(inv.Uuid, out var byUuid))
            {
                return MatchesIdentity(inv, byUuid) ? byUuid : null;
            }
            if (_ambiguousUuids.Contains(inv.Uuid)) return null;
            if (!string.IsNullOrWhiteSpace(inv.InvoiceId)
                && !string.IsNullOrWhiteSpace(inv.CustomerVkn)
                && _byDocumentNoAndVkn.TryGetValue($"{inv.InvoiceId}|{inv.CustomerVkn}", out var byDocAndVkn))
            {
                return MatchesIdentity(inv, byDocAndVkn) ? byDocAndVkn : null;
            }
            if (!string.IsNullOrWhiteSpace(inv.InvoiceId) && _byDocumentNo.TryGetValue(inv.InvoiceId, out var byDoc))
            {
                return MatchesIdentity(inv, byDoc) ? byDoc : null;
            }

            // Standard 16-char GIB e-invoice format: AAA + YYYY + 9-digit order no (e.g., EBR2026000005228 -> EBR26 / 5228 or EFT261 / 799)
            if (inv.InvoiceId.Length == 16 && int.TryParse(inv.InvoiceId.AsSpan(7, 9), out var orderNo) && orderNo > 0)
            {
                var prefix5 = string.Concat(inv.InvoiceId.AsSpan(0, 3), inv.InvoiceId.AsSpan(5, 2));
                if (!string.IsNullOrWhiteSpace(inv.CustomerVkn)
                    && _byPrefixVknOrder.TryGetValue($"{prefix5}|{inv.CustomerVkn}|{orderNo}", out var byVkn))
                {
                    return MatchesIdentity(inv, byVkn) ? byVkn : null;
                }
                if (_byExactSerieOrder.TryGetValue($"{prefix5}|{orderNo}", out var byExact))
                {
                    return MatchesIdentity(inv, byExact) ? byExact : null;
                }
            }

            return null;
        }

        private static bool MatchesIdentity(AuthInboxInvoiceRaw invoice, MikroMatchedInvoice candidate) =>
            (string.IsNullOrWhiteSpace(invoice.CustomerVkn)
                || candidate.CustomerVkn.Equals(invoice.CustomerVkn.Trim(), StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrWhiteSpace(invoice.Uuid) || string.IsNullOrWhiteSpace(candidate.Uuid)
                || candidate.Uuid.Equals(invoice.Uuid.Trim(), StringComparison.OrdinalIgnoreCase));

        private static void AddUnique(
            IDictionary<string, MikroMatchedInvoice> index,
            ISet<string> ambiguousKeys,
            string key,
            MikroMatchedInvoice value)
        {
            if (ambiguousKeys.Contains(key))
            {
                return;
            }

            if (index.TryGetValue(key, out var existing) && existing != value)
            {
                index.Remove(key);
                ambiguousKeys.Add(key);
                return;
            }

            index.TryAdd(key, value);
        }
    }

    private sealed record OutgoingEInvoiceSnapshot(int TotalCount, int MissingUuidCount, IReadOnlyList<EBelgeGidenFaturaIssueDto> Issues);

    private sealed record MikroEmptyDespatchSnapshot(int TotalCount, IReadOnlyList<EBelgeIrsaliyeIssueDto> Items);

    internal static (string Status, string Issue) EvaluateVatComparison(
        int rate, decimal zNet, decimal zTax, decimal stockNet, decimal stockTax,
        decimal journal600, decimal journal391, bool available)
    {
        if (!available)
            return (MonitoringStatus.SourceUnavailable, "KDV karsilastirmasi icin gereken kaynaklar okunamadi.");
        if (zNet == 0m && zTax == 0m && stockNet == 0m && stockTax == 0m && journal600 == 0m && journal391 == 0m)
            return (MonitoringStatus.NotApplicable, string.Empty);
        var expected = Math.Round(journal600 * rate / 100m, 2, MidpointRounding.AwayFromZero);
        if (Math.Abs(journal391 - expected) > 50m && journal600 != 0m)
            return (MonitoringStatus.Critical, $"%{rate} icin 600 matrahi ile 391 KDV tutari uyusmuyor.");
        var netDifference = Math.Max(Math.Abs(zNet - stockNet), Math.Abs(stockNet - journal600));
        var taxDifference = Math.Max(Math.Abs(zTax - stockTax), Math.Abs(stockTax - journal391));
        if (netDifference > 100m || taxDifference > 100m)
            return (MonitoringStatus.Warning, $"%{rate} diliminde matrah farki {netDifference:N2} TL, KDV farki {taxDifference:N2} TL.");
        return (MonitoringStatus.Completed, string.Empty);
    }
}
