using System.Data;
using System.Globalization;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using Microsoft.Data.SqlClient;

namespace FurpaMerkezApi.Infrastructure.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

public sealed partial class MuhasebeIzlemeMerkeziService
{
    public async Task<DonemAnaliziDto> GetDonemAnaliziAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = ValidateDateRange(request.StartDate, request.EndDate);
        var nextEndDate = endDate.AddDays(1);

        var periodTask = CaptureAsync(
            "Mikro donem Z/yevmiye",
            () => LoadPeriodZAndJournalRowsAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var salesTask = CaptureAsync(
            "Mikro donem satis",
            () => LoadPeriodSalesByWarehouseDayAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var unbalancedTask = CaptureAsync(
            "Dengesiz yevmiye",
            () => CountUnbalancedSlipsAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var eDocCountTask = CaptureAsync(
            "E-Belge ozet",
            () => CountOpenEDocumentIssuesAsync(startDate, nextEndDate, cancellationToken));
        var transitCountTask = CaptureAsync(
            "Yoldaki stok",
            () => LoadDelayedTransitQuickStatsAsync(request.WarehouseNo, cancellationToken));

        await Task.WhenAll(periodTask, salesTask, unbalancedTask, eDocCountTask, transitCountTask);

        var periodResult = await periodTask;
        var salesResult = await salesTask;
        var unbalancedResult = await unbalancedTask;
        var eDocResult = await eDocCountTask;
        var transitResult = await transitCountTask;

        var warnings = new[]
            {
                periodResult.Error,
                salesResult.Error,
                unbalancedResult.Error,
                eDocResult.Error,
                transitResult.Error
            }
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => w!)
            .Append("Yoldaki stok kapanis kontrolu secilen donemden bagimsiz, bugunku acik sevklerin anlik gorunumudur.")
            .Concat(request.WarehouseNo.HasValue
                ? ["E-belge kapanis sayilari depo bilgisi tasimayan Auth DB kayitlari nedeniyle tum depolari kapsar."]
                : [])
            .ToArray();

        var zRows = periodResult.Value ?? [];
        var salesRows = salesResult.Value ?? [];

        var allDates = Enumerable.Range(0, (endDate - startDate).Days + 1)
            .Select(offset => startDate.AddDays(offset))
            .ToArray();

        var warehouseNames = new Dictionary<int, string>();
        foreach (var row in zRows)
        {
            warehouseNames.TryAdd(row.WarehouseNo, row.WarehouseName);
        }
        foreach (var row in salesRows)
        {
            warehouseNames.TryAdd(row.WarehouseNo, row.WarehouseName);
        }

        var warehouseNos = warehouseNames.Keys
            .Where(w => !request.WarehouseNo.HasValue || w == request.WarehouseNo.Value)
            .OrderBy(w => w)
            .ToArray();

        var zByWhDate = zRows.ToDictionary(r => (r.WarehouseNo, r.BusinessDate.Date));
        var salesByWhDate = salesRows.ToDictionary(r => (r.WarehouseNo, r.BusinessDate.Date));

        var heatmapRows = new List<DonemIsiHaritasiRowDto>(warehouseNos.Length);
        var warehouseScores = new List<DonemSubeSaglikItemDto>(warehouseNos.Length);

        var completedCells = 0;
        var warningCells = 0;
        var criticalCells = 0;

        foreach (var whNo in warehouseNos)
        {
            var whName = warehouseNames[whNo];
            var cells = new List<DonemIsiHaritasiCellDto>(allDates.Length);
            var completedDays = 0;
            var warningDays = 0;
            var criticalDays = 0;
            var missingJournalDays = 0;
            var totalSales = 0m;
            var totalZ = 0m;
            string? topIssue = null;

            foreach (var day in allDates)
            {
                zByWhDate.TryGetValue((whNo, day), out var z);
                salesByWhDate.TryGetValue((whNo, day), out var sale);
                var saleAmount = sale?.SalesAmount ?? 0m;
                var zCount = z?.ReportCount ?? 0;
                var jCount = z?.JournalCount ?? 0;
                var zAmount = z?.ReportAmount ?? 0m;
                var sentWithoutJournal = z?.SentWithoutJournalCount ?? 0;
                var duplicateJournal = z?.DuplicateJournalCount ?? 0;

                totalSales += saleAmount;
                totalZ += zAmount;

                string status;
                string issue;
                if (periodResult.Error is not null || salesResult.Error is not null)
                {
                    status = MonitoringStatus.SourceUnavailable;
                    issue = "Z/yevmiye veya satis kaynagi okunamadigi icin kontrol yapilamadi.";
                    topIssue ??= issue;
                }
                else if (zCount == 0 && Math.Abs(saleAmount) <= AmountTolerance)
                {
                    status = MonitoringStatus.NotApplicable;
                    issue = string.Empty;
                }
                else if (sentWithoutJournal > 0 || duplicateJournal > 0)
                {
                    status = MonitoringStatus.Critical;
                    issue = sentWithoutJournal > 0
                        ? $"{sentWithoutJournal} gonderildi isaretli Z raporu yevmiyesiz"
                        : $"{duplicateJournal} mukerrer yevmiye fisi";
                    criticalDays++;
                    criticalCells++;
                    missingJournalDays += sentWithoutJournal > 0 ? 1 : 0;
                    topIssue ??= issue;
                }
                else if (zCount > 0 && jCount < zCount)
                {
                    var ageDays = Math.Max(0, (DateTime.Today - day).Days);
                    missingJournalDays++;
                    if (ageDays >= 7)
                    {
                        status = MonitoringStatus.Critical;
                        criticalDays++;
                        criticalCells++;
                    }
                    else if (ageDays >= 3)
                    {
                        status = MonitoringStatus.Warning;
                        warningDays++;
                        warningCells++;
                    }
                    else
                    {
                        status = MonitoringStatus.Waiting;
                    }
                    issue = $"{zCount - jCount} Z raporu yevmiye bekliyor";
                    topIssue ??= issue;
                }
                else if (zCount == 0 && Math.Abs(saleAmount) > AmountTolerance)
                {
                    status = MonitoringStatus.Warning;
                    warningDays++;
                    warningCells++;
                    issue = "Satis var ancak Z raporu kaydi yok";
                    topIssue ??= issue;
                }
                else
                {
                    status = MonitoringStatus.Completed;
                    completedDays++;
                    completedCells++;
                    issue = string.Empty;
                }

                cells.Add(new DonemIsiHaritasiCellDto(day, status, zCount, jCount, zAmount, issue));
            }

            var activeDays = Math.Max(1, completedDays + warningDays + criticalDays + cells.Count(c => c.Status == MonitoringStatus.Waiting));
            var penalty = (criticalDays * 25.0 + warningDays * 10.0) / activeDays * 4.0;
            var healthScore = Math.Clamp((int)Math.Round(100.0 - penalty), 0, 100);
            var unavailable = cells.Any(c => c.Status == MonitoringStatus.SourceUnavailable);
            if (unavailable) healthScore = 0;
            var whStatus = unavailable ? MonitoringStatus.SourceUnavailable : criticalDays > 0
                ? MonitoringStatus.Critical
                : warningDays > 0
                    ? MonitoringStatus.Warning
                    : completedDays > 0
                        ? MonitoringStatus.Completed
                        : MonitoringStatus.Waiting;

            heatmapRows.Add(new DonemIsiHaritasiRowDto(whNo, whName, healthScore, cells));
            warehouseScores.Add(new DonemSubeSaglikItemDto(
                whNo,
                whName,
                healthScore,
                whStatus,
                totalSales,
                totalZ,
                completedDays,
                warningDays,
                criticalDays,
                missingJournalDays,
                topIssue ?? "Sorun gorunmuyor"));
        }

        var zByDate = zRows.ToLookup(r => r.BusinessDate.Date);
        var salesByDate = salesRows.ToLookup(r => r.BusinessDate.Date);
        var cellsByDate = heatmapRows.SelectMany(r => r.Cells).ToLookup(c => c.Date);
        var dailyTrend = allDates.Select(day =>
        {
            var dayZ = zByDate[day].ToArray();
            var daySales = salesByDate[day].Sum(r => r.SalesAmount);
            var dayCells = cellsByDate[day].ToArray();
            return new DonemGunlukTrendItemDto(
                day,
                daySales,
                dayZ.Sum(r => r.ReportAmount),
                dayZ.Sum(r => r.JournalDebitTotal),
                dayZ.Sum(r => r.ReportCount),
                dayZ.Sum(r => r.JournalCount),
                dayCells.Count(c => c.Status == MonitoringStatus.Completed),
                dayCells.Count(c => c.Status == MonitoringStatus.Warning),
                dayCells.Count(c => c.Status == MonitoringStatus.Critical));
        }).ToArray();

        var totalZReports = zRows.Sum(r => r.ReportCount);
        var totalMissingJournals = zRows.Sum(r => Math.Max(0, r.ReportCount - r.JournalCount));
        var missingJournalAmount = zRows.Where(r => r.JournalCount < r.ReportCount).Sum(r => r.ReportAmount);
        var unbalancedStats = unbalancedResult.Value;
        var eDocStats = eDocResult.Value;
        var transitStats = transitResult.Value;

        var checklist = new List<DonemKapanisKontrolItemDto>
        {
            new(
                "Z_TO_JOURNAL",
                "Z Raporu → Muhasebe Yevmiye Tamligi",
                "Satis & Yevmiye",
                periodResult.Error is not null ? MonitoringStatus.SourceUnavailable
                    : totalMissingJournals == 0 ? MonitoringStatus.Completed : (criticalCells > 0 ? MonitoringStatus.Critical : MonitoringStatus.Warning),
                Math.Max(0, totalZReports - totalMissingJournals),
                totalMissingJournals,
                missingJournalAmount,
                periodResult.Error is not null ? "Z/yevmiye kaynagi okunamadi; donem tamligi kontrol edilemedi."
                    : totalMissingJournals == 0
                    ? $"Donemdeki {totalZReports} Z raporunun tamami yevmiyelesmis."
                    : $"{totalMissingJournals} Z raporu henuz yevmiyelesmemis veya eksik.",
                "zreport"),
            new(
                "JOURNAL_BALANCE",
                "Yevmiye Fisleri Borc = Alacak Dengesi",
                "Mizan & Yevmiye",
                unbalancedResult.Error is not null
                    ? MonitoringStatus.SourceUnavailable
                    : unbalancedStats.UnbalancedCount == 0 ? MonitoringStatus.Completed : MonitoringStatus.Critical,
                Math.Max(0, unbalancedStats.TotalSlipCount - unbalancedStats.UnbalancedCount),
                unbalancedStats.UnbalancedCount,
                unbalancedStats.TotalDifference,
                unbalancedResult.Error is not null
                    ? "Yevmiye denge kontrolu yapilamadi."
                    : unbalancedStats.UnbalancedCount == 0
                        ? $"{unbalancedStats.TotalSlipCount} muhasebe fisinin tamami dengeli."
                        : $"{unbalancedStats.UnbalancedCount} muhasebe fisinde borc/alacak farki var.",
                "journalhealth"),
            new(
                "EDOC_INTEGRITY",
                "E-Fatura & E-Irsaliye Uyumsoft Mutabakati",
                "E-Belge",
                eDocResult.Error is not null
                    ? MonitoringStatus.SourceUnavailable
                    : eDocStats.CriticalCount > 0 ? MonitoringStatus.Critical : (eDocStats.WarningCount > 0 ? MonitoringStatus.Warning : MonitoringStatus.Completed),
                eDocStats.ProcessedInboxCount,
                eDocStats.CriticalCount + eDocStats.WarningCount,
                eDocStats.UnprocessedInboxAmount,
                eDocResult.Error is not null
                    ? "E-Belge durumu okunamadi."
                    : eDocStats.CriticalCount + eDocStats.WarningCount == 0
                        ? "Bekleyen e-irsaliye veya islenmemis gelen e-fatura gorunmuyor."
                        : $"{eDocStats.UnprocessedInboxCount} islenmemis gelen e-fatura, {eDocStats.NonCompletedEDespatchCount} tamamlanmamis e-irsaliye.",
                "edocument"),
            new(
                "STOCK_TRANSIT",
                "Anlik 3+ Gun Yolda Bekleyen Depolar Arasi Sevkler (153)",
                "Stok & Lojistik",
                transitResult.Error is not null
                    ? MonitoringStatus.SourceUnavailable
                    : transitStats.DelayedCount == 0 ? MonitoringStatus.Completed : (transitStats.DelayedCount >= 5 ? MonitoringStatus.Critical : MonitoringStatus.Warning),
                Math.Max(0, transitStats.TotalCount - transitStats.DelayedCount),
                transitStats.DelayedCount,
                transitStats.DelayedAmount,
                transitResult.Error is not null
                    ? "Yoldaki sevk bilgisi okunamadi."
                    : transitStats.DelayedCount == 0
                        ? "3 gunu asan yoldaki sevk bulunmuyor."
                        : $"{transitStats.DelayedCount} sevk 3+ gundur teslim alinmamis.",
                "inventory")
        };

        var avgHealth = warehouseScores.Count > 0
            ? (int)Math.Round(warehouseScores.Average(w => w.HealthScore))
            : 0;

        var summary = new DonemAnaliziSummaryDto(
            allDates.Length,
            warehouseNos.Length,
            dailyTrend.Sum(d => d.SalesAmount),
            dailyTrend.Sum(d => d.ZReportAmount),
            dailyTrend.Sum(d => d.JournalDebitAmount),
            avgHealth,
            completedCells,
            warningCells,
            criticalCells,
            checklist.Count(c => c.Status == MonitoringStatus.Completed),
            checklist.Count);

        return new DonemAnaliziDto(
            startDate,
            endDate,
            DateTime.UtcNow,
            request.WarehouseNo,
            warnings,
            summary,
            dailyTrend,
            warehouseScores.OrderBy(w => w.HealthScore).ThenBy(w => w.WarehouseNo).ToArray(),
            heatmapRows.OrderBy(r => r.HealthScore).ThenBy(r => r.WarehouseNo).ToArray(),
            checklist,
            periodResult.Error is null && salesResult.Error is null && unbalancedResult.Error is null
                && eDocResult.Error is null && transitResult.Error is null);
    }

    public async Task<TahsilatBankaMutabakatDto> GetTahsilatBankaMutabakatAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken)
    {
        var (startDate, endDate) = ValidateDateRange(request.StartDate, request.EndDate);
        var nextEndDate = endDate.AddDays(1);

        var zBankTask = CaptureAsync(
            "Mikro Z banka detay",
            () => LoadZReportBankTotalsAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var zCashTask = CaptureAsync(
            "Mikro Z nakit",
            () => LoadZReportCashByWarehouseAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var furpaSummaryTask = CaptureAsync(
            "Mikro Icmal / Furpa Odeme Katalogu",
            () => LoadCashSummariesAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var accountingPoolsTask = CaptureAsync(
            "Mikro Muhasebe Havuzlari",
            () => LoadAccountingCollectionPoolsAsync(startDate, nextEndDate, request.WarehouseNo, cancellationToken));
        var current120Task = ReadCurrentAccountsAsync();

        await Task.WhenAll(zBankTask, zCashTask, furpaSummaryTask, accountingPoolsTask, current120Task);

        async Task<CapturedResult<Dictionary<string, decimal>>> ReadCurrentAccountsAsync()
        {
            var summaries = await furpaSummaryTask;
            var codes = (summaries.Value ?? []).Where(s => s.PaymentGenus is 2 or 5)
                .Select(s => s.AccountCode).Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return await CaptureAsync("Mikro Yemek/Pazaryeri Cari",
                () => LoadMikroCurrentByAccountCodesAsync(startDate, nextEndDate, request.WarehouseNo, codes, cancellationToken));
        }

        var zBankResult = await zBankTask;
        var zCashResult = await zCashTask;
        var furpaSummaryResult = await furpaSummaryTask;
        var accountingPoolsResult = await accountingPoolsTask;
        var current120Result = await current120Task;

        var warnings = new[]
            {
                zBankResult.Error,
                zCashResult.Error,
                furpaSummaryResult.Error,
                accountingPoolsResult.Error,
                current120Result.Error
            }
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Select(w => w!)
            .ToArray();

        var zBankRows = zBankResult.Value ?? [];
        var furpaSummaries = furpaSummaryResult.Value ?? [];
        var accountingPools = accountingPoolsResult.Value ?? new AccountingPoolSnapshot(0, 0, 0, new Dictionary<int, (decimal, decimal)>());
        var currentByCode = current120Result.Value ?? new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var bankAvailable = zBankResult.Error is null && furpaSummaryResult.Error is null;
        var cashAvailable = zCashResult.Error is null && furpaSummaryResult.Error is null && accountingPoolsResult.Error is null;
        var mealAvailable = furpaSummaryResult.Error is null && current120Result.Error is null;

        // Pool 1: Bank POS (PaymentGenus == 1)
        var bankSummaries = furpaSummaries.Where(s => s.PaymentGenus == 1).ToArray();
        var zBanks = zBankRows.ToLookup(z => NormalizeBankKey(z.BankName), StringComparer.OrdinalIgnoreCase);
        var summaryBanks = bankSummaries.ToLookup(s => NormalizeBankKey(s.PaymentName), StringComparer.OrdinalIgnoreCase);
        var bankNames = zBanks.Select(g => g.Key)
            .Concat(summaryBanks.Select(g => g.Key))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var bankPosRows = new List<BankaPosHavuzRowDto>();
        foreach (var key in bankNames)
        {
            var zMatched = zBanks[key].ToArray();
            var sMatched = summaryBanks[key].ToArray();

            var displayName = zMatched.FirstOrDefault()?.BankName ?? sMatched.FirstOrDefault()?.PaymentName ?? key;
            var paymentTypeNo = sMatched.FirstOrDefault()?.PaymentTypeNo;
            var accountCode = sMatched.FirstOrDefault()?.AccountCode ?? string.Empty;
            var valorDays = zMatched.Select(z => z.ValorDays).DefaultIfEmpty().Max();
            var zAmount = zMatched.Sum(z => z.Amount);
            var sAmount = sMatched.Sum(s => s.Amount);
            var diff = zAmount - sAmount;
            var absDiff = Math.Abs(diff);

            var status = !bankAvailable ? MonitoringStatus.SourceUnavailable : absDiff <= 1m
                ? MonitoringStatus.Completed
                : absDiff > 500m ? MonitoringStatus.Critical : MonitoringStatus.Warning;
            var issue = !bankAvailable ? "Z banka veya icmal kaynagi okunamadi; karsilastirma yapilamadi." : absDiff <= 1m
                ? string.Empty
                : $"Z Raporu ile Kasa Ozeti arasinda {diff:N2} TL banka POS farki var.";

            bankPosRows.Add(new BankaPosHavuzRowDto(
                displayName,
                paymentTypeNo,
                accountCode,
                valorDays,
                zAmount,
                sAmount,
                diff,
                endDate.AddDays(valorDays),
                status,
                issue));
        }

        // Pool 2: Cash Register per warehouse
        var zCashByWh = (zCashResult.Value ?? []).ToDictionary(r => r.WarehouseNo);
        var outflowByWh = furpaSummaries.Where(s => s.PaymentGenus is 3 or 4)
            .GroupBy(s => s.WarehouseNo).ToDictionary(g => g.Key, g => g.Sum(s => s.Amount));
        var cashWhNos = zCashByWh.Keys
            .Concat(outflowByWh.Keys)
            .Concat(accountingPools.Cash100ByWarehouse.Keys)
            .Distinct()
            .Where(w => !request.WarehouseNo.HasValue || w == request.WarehouseNo.Value)
            .OrderBy(w => w)
            .ToArray();

        var cashRows = new List<NakitKasaHavuzRowDto>(cashWhNos.Length);
        foreach (var whNo in cashWhNos)
        {
            zCashByWh.TryGetValue(whNo, out var zCash);
            outflowByWh.TryGetValue(whNo, out var outflow);
            accountingPools.Cash100ByWarehouse.TryGetValue(whNo, out var acc100);

            var zCashAmt = zCash?.CashTotal ?? 0m;
            var expectedNet = zCashAmt - outflow;
            var acc100Net = acc100.Debit - acc100.Credit;
            var diff = expectedNet - acc100Net;
            var absDiff = Math.Abs(diff);

            var status = !cashAvailable ? MonitoringStatus.SourceUnavailable
                : (zCashAmt == 0m && outflow == 0m && acc100.Debit == 0m && acc100.Credit == 0m)
                ? MonitoringStatus.NotApplicable
                : absDiff <= 10m
                    ? MonitoringStatus.Completed
                    : absDiff > 1000m ? MonitoringStatus.Critical : MonitoringStatus.Warning;
            var issue = !cashAvailable ? "Nakit karsilastirmasi icin gereken kaynaklar okunamadi."
                : status is MonitoringStatus.Completed or MonitoringStatus.NotApplicable
                ? string.Empty
                : acc100.Debit == 0m && zCashAmt > 0m
                    ? "Z raporu nakit tahsilati var ancak 100 Kasa muhasebe hareketi yok."
                    : $"Beklenen net nakit ile 100 Kasa net hareketi arasinda {diff:N2} TL fark var.";

            cashRows.Add(new NakitKasaHavuzRowDto(
                whNo,
                zCash?.WarehouseName ?? $"Depo {whNo}",
                zCashAmt,
                outflow,
                expectedNet,
                acc100.Debit,
                acc100.Credit,
                diff,
                status,
                issue));
        }

        // Pool 3: Meal Cards (PaymentGenus == 2) & Marketplaces (PaymentGenus == 5)
        var mealMarketplaceRows = BuildMealMarketplaceRows(furpaSummaries, currentByCode, mealAvailable);

        var bankPosZTotal = bankPosRows.Sum(r => r.ZReportAmount);
        var bankPosSTotal = bankPosRows.Sum(r => r.CashSummaryAmount);
        var cashZTotal = cashRows.Sum(r => r.ZReportCashTotal);
        var cashOutflowTotal = cashRows.Sum(r => r.CashSummaryOutflowTotal);
        var cash100NetTotal = cashRows.Sum(r => r.Accounting100Debit - r.Accounting100Credit);
        var mealTotal = mealMarketplaceRows.Where(r => r.PoolType == "YemekKarti").Sum(r => r.SummaryAmount);
        var marketTotal = mealMarketplaceRows.Where(r => r.PoolType == "Pazaryeri").Sum(r => r.SummaryAmount);
        var issueCount = bankPosRows.Count(r => r.Status is MonitoringStatus.Warning or MonitoringStatus.Critical)
                         + cashRows.Count(r => r.Status is MonitoringStatus.Warning or MonitoringStatus.Critical)
                         + mealMarketplaceRows.Count(r => r.Status is MonitoringStatus.Warning or MonitoringStatus.Critical);

        var summary = new TahsilatBankaSummaryDto(
            bankPosZTotal,
            bankPosSTotal,
            bankPosZTotal - bankPosSTotal,
            accountingPools.Bank108Total,
            accountingPools.Bank102Total,
            accountingPools.Commission780Total,
            cashZTotal,
            cashOutflowTotal,
            cash100NetTotal,
            (cashZTotal - cashOutflowTotal) - cash100NetTotal,
            mealTotal,
            marketTotal,
            mealMarketplaceRows.Sum(r => r.MikroCurrentAmount),
            issueCount);

        return new TahsilatBankaMutabakatDto(
            startDate,
            endDate,
            DateTime.UtcNow,
            request.WarehouseNo,
            warnings,
            summary,
            bankPosRows.OrderByDescending(r => Math.Abs(r.DifferenceAmount)).ThenBy(r => r.BankName).ToArray(),
            cashRows.OrderByDescending(r => Math.Abs(r.DifferenceAmount)).ThenBy(r => r.WarehouseNo).ToArray(),
            mealMarketplaceRows,
            bankAvailable && cashAvailable && mealAvailable);
    }

    private async Task<IReadOnlyList<PeriodWarehouseDayZRow>> LoadPeriodZAndJournalRowsAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH Reports AS
            (
                SELECT
                    CAST(t.[Date] AS date) AS BusinessDate,
                    t.TotalId,
                    b.BranchNo,
                    t.ZNo,
                    ISNULL(t.BillNo, 0) AS BillNo,
                    CONVERT(decimal(18, 2), ISNULL(t.GreatTotal, 0)) AS ReportAmount,
                    CAST(ISNULL(t.IsSent, 0) AS bit) AS IsSent,
                    COUNT(*) OVER (PARTITION BY CAST(t.[Date] AS date), b.BranchNo, t.ZNo) AS BranchZNoCount
                FROM dbo.ZReportTotals AS t WITH (READUNCOMMITTED)
                INNER JOIN dbo.CashRegisterBranches AS b WITH (READUNCOMMITTED)
                    ON b.CashRegisterNo = t.CashRegisterNo
                WHERE t.[Date] >= @startDate
                  AND t.[Date] < @nextEndDate
                  AND (@warehouseNo IS NULL OR b.BranchNo = @warehouseNo)
            ),
            JournalDocuments AS
            (
                SELECT
                    CAST(m.fis_tarih AS date) AS BusinessDate,
                    TRY_CONVERT(int, LTRIM(RTRIM(m.fis_sorumluluk_kodu))) AS WarehouseNo,
                    m.fis_sira_no AS SlipNo,
                    ISNULL(m.fis_tic_evrak_sira, 0) AS DocumentNo,
                    LTRIM(RTRIM(ISNULL(m.fis_tic_belgeno, ''))) AS ExternalDocumentNo,
                    CONVERT(decimal(18, 2), SUM(CASE WHEN m.fis_meblag0 > 0 THEN m.fis_meblag0 ELSE 0 END)) AS DebitTotal
                FROM dbo.MUHASEBE_FISLERI AS m WITH (READUNCOMMITTED)
                WHERE m.fis_tarih >= @startDate
                  AND m.fis_tarih < @nextEndDate
                  AND m.fis_ticari_tip = 2
                  AND m.fis_ticari_evraktip = 63
                  AND m.fis_aciklama1 = 'Z RAPORU'
                  AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(m.fis_sorumluluk_kodu))) = @warehouseNo)
                GROUP BY
                    CAST(m.fis_tarih AS date),
                    TRY_CONVERT(int, LTRIM(RTRIM(m.fis_sorumluluk_kodu))),
                    m.fis_sira_no,
                    ISNULL(m.fis_tic_evrak_sira, 0),
                    LTRIM(RTRIM(ISNULL(m.fis_tic_belgeno, '')))
            ),
            PerReport AS
            (
                SELECT
                    r.BusinessDate,
                    r.BranchNo,
                    r.TotalId,
                    r.ReportAmount,
                    r.IsSent,
                    COUNT(j.SlipNo) AS JournalDocCount,
                    ISNULL(SUM(j.DebitTotal), 0) AS JournalDebitTotal
                FROM Reports AS r
                LEFT JOIN JournalDocuments AS j
                    ON j.BusinessDate = r.BusinessDate
                   AND j.WarehouseNo = r.BranchNo
                   AND j.ExternalDocumentNo = CONVERT(nvarchar(50), r.ZNo)
                   AND (j.DocumentNo = CASE WHEN r.BillNo > 0 THEN r.BillNo ELSE r.ZNo END OR r.BranchZNoCount = 1)
                GROUP BY r.BusinessDate, r.BranchNo, r.TotalId, r.ReportAmount, r.IsSent
            )
            SELECT
                p.BusinessDate,
                p.BranchNo,
                ISNULL(d.dep_adi, CONCAT('Depo ', p.BranchNo)) AS WarehouseName,
                COUNT(*) AS ReportCount,
                SUM(CASE WHEN p.JournalDocCount >= 1 THEN 1 ELSE 0 END) AS JournalCount,
                SUM(CASE WHEN p.IsSent = 1 AND p.JournalDocCount = 0 THEN 1 ELSE 0 END) AS SentWithoutJournalCount,
                SUM(CASE WHEN p.JournalDocCount > 1 THEN 1 ELSE 0 END) AS DuplicateJournalCount,
                CONVERT(decimal(18, 2), SUM(p.ReportAmount)) AS ReportAmount,
                CONVERT(decimal(18, 2), SUM(p.JournalDebitTotal)) AS JournalDebitTotal
            FROM PerReport AS p
            LEFT JOIN dbo.DEPOLAR AS d WITH (READUNCOMMITTED)
                ON d.dep_no = p.BranchNo
            GROUP BY p.BusinessDate, p.BranchNo, d.dep_adi
            ORDER BY p.BranchNo, p.BusinessDate;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var rows = new List<PeriodWarehouseDayZRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new PeriodWarehouseDayZRow(
                reader.GetDateTime(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetInt32(6),
                reader.GetDecimal(7),
                reader.GetDecimal(8)));
        }
        return rows;
    }

    private async Task<IReadOnlyList<PeriodWarehouseDaySalesRow>> LoadPeriodSalesByWarehouseDayAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                CAST(c.cha_tarihi AS date) AS BusinessDate,
                TRY_CONVERT(int, LTRIM(RTRIM(c.cha_srmrkkodu))) AS WarehouseNo,
                ISNULL(d.dep_adi, CONCAT('Depo ', TRY_CONVERT(int, LTRIM(RTRIM(c.cha_srmrkkodu))))) AS WarehouseName,
                CONVERT(decimal(18, 2), SUM(CASE WHEN ISNULL(c.cha_normal_Iade, 0) = 1 THEN -ISNULL(c.cha_meblag, 0) ELSE ISNULL(c.cha_meblag, 0) END)) AS SalesAmount
            FROM dbo.CARI_HESAP_HAREKETLERI AS c WITH (READUNCOMMITTED)
            LEFT JOIN dbo.DEPOLAR AS d WITH (READUNCOMMITTED)
                ON d.dep_no = TRY_CONVERT(int, LTRIM(RTRIM(c.cha_srmrkkodu)))
            WHERE c.cha_tarihi >= @startDate
              AND c.cha_tarihi < @nextEndDate
              AND c.cha_evrak_tip = 63
              AND TRY_CONVERT(int, LTRIM(RTRIM(c.cha_srmrkkodu))) IS NOT NULL
              AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(c.cha_srmrkkodu))) = @warehouseNo)
            GROUP BY
                CAST(c.cha_tarihi AS date),
                TRY_CONVERT(int, LTRIM(RTRIM(c.cha_srmrkkodu))),
                d.dep_adi;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var rows = new List<PeriodWarehouseDaySalesRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new PeriodWarehouseDaySalesRow(
                reader.GetDateTime(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetDecimal(3)));
        }
        return rows;
    }

    private async Task<(int TotalSlipCount, int UnbalancedCount, decimal TotalDifference)> CountUnbalancedSlipsAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH Slips AS
            (
                SELECT
                    CAST(fis_tarih AS date) AS SlipDate,
                    fis_sira_no AS SlipNo,
                    ABS(CONVERT(decimal(18, 2), SUM(ISNULL(fis_meblag0, 0)))) AS NetDiff
                FROM dbo.MUHASEBE_FISLERI WITH (READUNCOMMITTED)
                WHERE fis_tarih >= @startDate
                  AND fis_tarih < @nextEndDate
                  AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu))) = @warehouseNo)
                GROUP BY CAST(fis_tarih AS date), fis_sira_no
            )
            SELECT
                COUNT(*) AS TotalSlipCount,
                ISNULL(SUM(CASE WHEN NetDiff > 0.01 THEN 1 ELSE 0 END), 0) AS UnbalancedCount,
                CONVERT(decimal(18, 2), ISNULL(SUM(CASE WHEN NetDiff > 0.01 THEN NetDiff ELSE 0 END), 0)) AS TotalDiff
            FROM Slips;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            return (reader.GetInt32(0), reader.GetInt32(1), reader.GetDecimal(2));
        }
        return (0, 0, 0m);
    }

    private async Task<(int ProcessedInboxCount, int UnprocessedInboxCount, decimal UnprocessedInboxAmount, int NonCompletedEDespatchCount, int CriticalCount, int WarningCount)> CountOpenEDocumentIssuesAsync(
        DateTime startDate,
        DateTime nextEndDate,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                (SELECT COUNT(*) FROM dbo.uyumsoft_inbox_invoices WITH (READUNCOMMITTED)
                 WHERE invoice_date >= @startDate AND invoice_date < @nextEndDate AND is_processed = 1) AS ProcessedInboxCount,
                (SELECT COUNT(*) FROM dbo.uyumsoft_inbox_invoices WITH (READUNCOMMITTED)
                 WHERE invoice_date >= @startDate AND invoice_date < @nextEndDate AND ISNULL(is_processed, 0) = 0) AS UnprocessedInboxCount,
                (SELECT CONVERT(decimal(18, 2), ISNULL(SUM(ISNULL(invoice_total, 0)), 0)) FROM dbo.uyumsoft_inbox_invoices WITH (READUNCOMMITTED)
                 WHERE invoice_date >= @startDate AND invoice_date < @nextEndDate AND ISNULL(is_processed, 0) = 0) AS UnprocessedInboxAmount,
                (SELECT COUNT(*) FROM dbo.edespatch_submissions WITH (READUNCOMMITTED)
                 WHERE status <> 'Completed'
                   AND created_at_utc >= @startDateUtc AND created_at_utc < @nextEndDateUtc) AS NonCompletedEDespatchCount,
                (SELECT COUNT(*) FROM dbo.edespatch_submissions WITH (READUNCOMMITTED)
                 WHERE status IN ('Unknown', 'NeedsReview')
                   AND created_at_utc >= @startDateUtc AND created_at_utc < @nextEndDateUtc) AS CriticalEDespatchCount;
            """;

        await using var connection = CreateAuthConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@startDateUtc", SqlDbType.DateTime2).Value = ToTurkeyUtc(startDate);
        command.Parameters.Add("@nextEndDateUtc", SqlDbType.DateTime2).Value = ToTurkeyUtc(nextEndDate);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            var processed = reader.GetInt32(0);
            var unprocessed = reader.GetInt32(1);
            var unprocessedAmt = reader.GetDecimal(2);
            var nonCompletedEd = reader.GetInt32(3);
            var criticalEd = reader.GetInt32(4);
            var warningCount = unprocessed + Math.Max(0, nonCompletedEd - criticalEd);
            return (processed, unprocessed, unprocessedAmt, nonCompletedEd, criticalEd, warningCount);
        }
        return (0, 0, 0m, 0, 0, 0);
    }

    private async Task<(int TotalCount, int DelayedCount, decimal DelayedAmount)> LoadDelayedTransitQuickStatsAsync(
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH Docs AS
            (
                SELECT
                    sth_evrakno_seri,
                    sth_evrakno_sira,
                    MIN(CAST(sth_tarih AS date)) AS DocDate,
                    CONVERT(decimal(18, 2), SUM(
                        ISNULL(sth_tutar, 0) + ISNULL(sth_vergi, 0)
                        - ISNULL(sth_iskonto1, 0) - ISNULL(sth_iskonto2, 0) - ISNULL(sth_iskonto3, 0)
                        - ISNULL(sth_iskonto4, 0) - ISNULL(sth_iskonto5, 0) - ISNULL(sth_iskonto6, 0)
                    )) AS TotalAmount
                FROM dbo.STOK_HAREKETLERI WITH (READUNCOMMITTED)
                WHERE sth_evraktip = 17
                  AND sth_giris_depo_no = 60
                  AND sth_nakliyedurumu = 0
                  AND sth_tarih >= DATEADD(DAY, -90, CAST(GETDATE() AS date))
                  AND (@warehouseNo IS NULL OR sth_cikis_depo_no = @warehouseNo)
                GROUP BY sth_evrakno_seri, sth_evrakno_sira
            )
            SELECT
                COUNT(*) AS TotalCount,
                ISNULL(SUM(CASE WHEN DATEDIFF(DAY, DocDate, CAST(GETDATE() AS date)) >= 3 THEN 1 ELSE 0 END), 0) AS DelayedCount,
                CONVERT(decimal(18, 2), ISNULL(SUM(CASE WHEN DATEDIFF(DAY, DocDate, CAST(GETDATE() AS date)) >= 3 THEN TotalAmount ELSE 0 END), 0)) AS DelayedAmount
            FROM Docs;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (await reader.ReadAsync(cancellationToken))
        {
            return (reader.GetInt32(0), reader.GetInt32(1), reader.GetDecimal(2));
        }
        return (0, 0, 0m);
    }

    private async Task<IReadOnlyList<ZBankTotalRow>> LoadZReportBankTotalsAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                LTRIM(RTRIM(ISNULL(bd.Bank, 'Bilinmeyen'))) AS BankName,
                ISNULL(MAX(v.ValorDay), 0) AS ValorDays,
                CONVERT(decimal(18, 2), SUM(ISNULL(bd.BankAmount, 0))) AS Amount
            FROM dbo.ZReportBankDetails AS bd WITH (READUNCOMMITTED)
            INNER JOIN dbo.ZReportTotals AS t WITH (READUNCOMMITTED)
                ON t.TotalId = bd.TotalId
            INNER JOIN dbo.CashRegisterBranches AS b WITH (READUNCOMMITTED)
                ON b.CashRegisterNo = t.CashRegisterNo
            LEFT JOIN (SELECT LTRIM(RTRIM(Bank)) AS Bank, MAX(ValorDay) AS ValorDay
                       FROM dbo.ZReportValors WITH (READUNCOMMITTED)
                       GROUP BY LTRIM(RTRIM(Bank))) AS v
                ON LTRIM(RTRIM(v.Bank)) = LTRIM(RTRIM(bd.Bank))
            WHERE t.[Date] >= @startDate
              AND t.[Date] < @nextEndDate
              AND (@warehouseNo IS NULL OR b.BranchNo = @warehouseNo)
            GROUP BY LTRIM(RTRIM(ISNULL(bd.Bank, 'Bilinmeyen')));
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var rows = new List<ZBankTotalRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ZBankTotalRow(reader.GetString(0), reader.GetInt32(1), reader.GetDecimal(2)));
        }
        return rows;
    }

    private async Task<IReadOnlyList<ZCashWarehouseRow>> LoadZReportCashByWarehouseAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                b.BranchNo,
                ISNULL(d.dep_adi, CONCAT('Depo ', b.BranchNo)) AS WarehouseName,
                CONVERT(decimal(18, 2), SUM(ISNULL(t.CashPaymentTotal, 0))) AS CashTotal
            FROM dbo.ZReportTotals AS t WITH (READUNCOMMITTED)
            INNER JOIN dbo.CashRegisterBranches AS b WITH (READUNCOMMITTED)
                ON b.CashRegisterNo = t.CashRegisterNo
            LEFT JOIN dbo.DEPOLAR AS d WITH (READUNCOMMITTED)
                ON d.dep_no = b.BranchNo
            WHERE t.[Date] >= @startDate
              AND t.[Date] < @nextEndDate
              AND (@warehouseNo IS NULL OR b.BranchNo = @warehouseNo)
            GROUP BY b.BranchNo, d.dep_adi;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var rows = new List<ZCashWarehouseRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ZCashWarehouseRow(reader.GetInt32(0), reader.GetString(1), reader.GetDecimal(2)));
        }
        return rows;
    }

    private async Task<IReadOnlyList<CashSummaryRow>> LoadCashSummariesAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(AccountingMonitoringQueries.CashSummaries, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var amounts = new List<CashSummaryAmountRow>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                amounts.Add(new(reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetDecimal(3)));
        }
        if (amounts.Count == 0) return [];

        await using var catalogConnection = CreateFurpaConnection();
        await catalogConnection.OpenAsync(cancellationToken);
        await using var catalogCommand = new SqlCommand(AccountingMonitoringQueries.PaymentTypes, catalogConnection) { CommandTimeout = GetCommandTimeoutSeconds() };
        var catalog = new List<CashSummaryPaymentType>();
        await using (var reader = await catalogCommand.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                catalog.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3)));
        }
        return MatchCashSummaries(amounts, catalog);
    }

    private async Task<AccountingPoolSnapshot> LoadAccountingCollectionPoolsAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT
                LEFT(LTRIM(RTRIM(fis_hesap_kod)), 3) AS Prefix,
                TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu))) AS WarehouseNo,
                CONVERT(decimal(18, 2), SUM(CASE WHEN fis_meblag0 > 0 THEN fis_meblag0 ELSE 0 END)) AS DebitTotal,
                CONVERT(decimal(18, 2), SUM(CASE WHEN fis_meblag0 < 0 THEN -fis_meblag0 ELSE 0 END)) AS CreditTotal
            FROM dbo.MUHASEBE_FISLERI WITH (READUNCOMMITTED)
            WHERE fis_tarih >= @startDate
              AND fis_tarih < @nextEndDate
              AND LEFT(LTRIM(RTRIM(fis_hesap_kod)), 3) IN ('100', '102', '108', '780')
              AND (@warehouseNo IS NULL OR TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu))) = @warehouseNo)
            GROUP BY LEFT(LTRIM(RTRIM(fis_hesap_kod)), 3), TRY_CONVERT(int, LTRIM(RTRIM(fis_sorumluluk_kodu)));
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;

        var bank108 = 0m;
        var bank102 = 0m;
        var comm780 = 0m;
        var cash100ByWh = new Dictionary<int, (decimal Debit, decimal Credit)>();

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var prefix = reader.GetString(0);
            var wh = reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1);
            var debit = reader.GetDecimal(2);
            var credit = reader.GetDecimal(3);

            switch (prefix)
            {
                case "108":
                    bank108 += debit;
                    break;
                case "102":
                    bank102 += debit;
                    break;
                case "780":
                    comm780 += debit;
                    break;
                case "100" when wh.HasValue:
                    cash100ByWh.TryGetValue(wh.Value, out var current);
                    cash100ByWh[wh.Value] = (current.Debit + debit, current.Credit + credit);
                    break;
            }
        }

        return new AccountingPoolSnapshot(bank108, bank102, comm780, cash100ByWh);
    }

    private async Task<Dictionary<string, decimal>> LoadMikroCurrentByAccountCodesAsync(
        DateTime startDate,
        DateTime nextEndDate,
        int? warehouseNo,
        IReadOnlyCollection<string> accountCodes,
        CancellationToken cancellationToken)
    {
        if (accountCodes.Count == 0) return new(StringComparer.OrdinalIgnoreCase);
        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(AccountingMonitoringQueries.CurrentAccounts, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@startDate", startDate);
        command.Parameters.AddWithValue("@nextEndDate", nextEndDate);
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;
        command.Parameters.Add("@accountCodes", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(accountCodes);

        var dict = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            dict[reader.GetString(0)] = reader.GetDecimal(1);
        }
        return dict;
    }

    private static string NormalizeBankKey(string name)
    {
        var normalized = name.Trim().ToLower(CultureInfo.GetCultureInfo("tr-TR"))
            .Replace("ı", "i", StringComparison.Ordinal)
            .Replace("ş", "s", StringComparison.Ordinal)
            .Replace("ğ", "g", StringComparison.Ordinal)
            .Replace("ü", "u", StringComparison.Ordinal)
            .Replace("ö", "o", StringComparison.Ordinal)
            .Replace("ç", "c", StringComparison.Ordinal);

        if (normalized.Contains("is bank", StringComparison.Ordinal) || normalized.Contains("isbank", StringComparison.Ordinal))
            return "is bankasi";
        if (normalized.Contains("yapi kredi", StringComparison.Ordinal) || normalized.Contains("yapikredi", StringComparison.Ordinal))
            return "yapi kredi";
        if (normalized.Contains("ziraat", StringComparison.Ordinal))
            return "ziraat bankasi";
        if (normalized.Contains("halk", StringComparison.Ordinal))
            return "halkbank";
        if (normalized.Contains("akbank", StringComparison.Ordinal))
            return "akbank";
        if (normalized.Contains("teb", StringComparison.Ordinal))
            return "teb";
        return normalized;
    }

    private sealed record PeriodWarehouseDayZRow(
        DateTime BusinessDate,
        int WarehouseNo,
        string WarehouseName,
        int ReportCount,
        int JournalCount,
        int SentWithoutJournalCount,
        int DuplicateJournalCount,
        decimal ReportAmount,
        decimal JournalDebitTotal);

    private sealed record PeriodWarehouseDaySalesRow(
        DateTime BusinessDate,
        int WarehouseNo,
        string WarehouseName,
        decimal SalesAmount);

    private sealed record ZBankTotalRow(string BankName, int ValorDays, decimal Amount);

    private sealed record ZCashWarehouseRow(int WarehouseNo, string WarehouseName, decimal CashTotal);

    internal sealed record CashSummaryAmountRow(int WarehouseNo, int PaymentTypeNo, int RowCount, decimal Amount);

    internal sealed record CashSummaryPaymentType(int PaymentTypeNo, string PaymentName, int PaymentGenus, string AccountCode);

    internal sealed record CashSummaryRow(
        int WarehouseNo,
        int PaymentTypeNo,
        string PaymentName,
        int PaymentGenus,
        string AccountCode,
        int RowCount,
        decimal Amount);

    internal static IReadOnlyList<CashSummaryRow> MatchCashSummaries(
        IReadOnlyList<CashSummaryAmountRow> amounts, IReadOnlyList<CashSummaryPaymentType> catalog)
    {
        var byNumber = catalog.ToDictionary(p => p.PaymentTypeNo);
        return amounts.Select(a =>
        {
            byNumber.TryGetValue(a.PaymentTypeNo, out var payment);
            if (payment is null && a.PaymentTypeNo != 500)
                throw new InvalidOperationException($"Icmal odeme tipi katalogda bulunamadi: {a.PaymentTypeNo}.");
            return new CashSummaryRow(a.WarehouseNo, a.PaymentTypeNo, payment?.PaymentName ?? "Nakit",
                payment?.PaymentGenus ?? 0, payment?.AccountCode ?? string.Empty, a.RowCount, a.Amount);
        }).ToArray();
    }

    internal static IReadOnlyList<YemekPazaryeriHavuzRowDto> BuildMealMarketplaceRows(
        IReadOnlyList<CashSummaryRow> summaries, IReadOnlyDictionary<string, decimal> currentByCode, bool available)
    {
        // One current account may be used by several payment methods (e.g. POS and coupons).
        return summaries.Where(s => s.PaymentGenus is 2 or 5)
            .GroupBy(s => string.IsNullOrWhiteSpace(s.AccountCode) ? $"payment:{s.PaymentTypeNo}" : s.AccountCode.ToUpperInvariant())
            .Select(g =>
            {
                var first = g.First();
                var amount = g.Sum(s => s.Amount);
                var current = currentByCode.GetValueOrDefault(first.AccountCode);
                var difference = amount - current;
                var status = !available ? MonitoringStatus.SourceUnavailable
                    : string.IsNullOrWhiteSpace(first.AccountCode) ? MonitoringStatus.Warning
                    : amount == 0m && current == 0m ? MonitoringStatus.NotApplicable
                    : Math.Abs(difference) <= 5m ? MonitoringStatus.Completed : MonitoringStatus.Warning;
                var issue = !available ? "Icmal veya cari kaynagi okunamadi; karsilastirma yapilamadi."
                    : string.IsNullOrWhiteSpace(first.AccountCode) ? "Odeme tipinin cari hesap eslemesi eksik."
                    : status == MonitoringStatus.Warning ? $"Icmal ile Mikro net cari hareketi arasinda {difference:N2} TL fark var." : string.Empty;
                return new YemekPazaryeriHavuzRowDto(first.PaymentGenus == 2 ? "YemekKarti" : "Pazaryeri",
                    first.PaymentTypeNo, string.Join(" / ", g.Select(s => s.PaymentName).Distinct()),
                    first.AccountCode, g.Sum(s => s.RowCount), amount, current, difference, status, issue);
            }).OrderBy(r => r.PoolType).ThenByDescending(r => r.SummaryAmount).ToArray();
    }

    private sealed record AccountingPoolSnapshot(
        decimal Bank108Total,
        decimal Bank102Total,
        decimal Commission780Total,
        Dictionary<int, (decimal Debit, decimal Credit)> Cash100ByWarehouse);
}
