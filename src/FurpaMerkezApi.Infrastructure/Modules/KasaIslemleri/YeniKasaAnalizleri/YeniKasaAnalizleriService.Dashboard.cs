using System.Globalization;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.YeniKasaAnalizleri;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.YeniKasaAnalizleri;

public sealed partial class YeniKasaAnalizleriService
{
    public async Task<YeniKasaDashboardOzetDto> GetDashboardOzetiAsync(
        YeniKasaAnalizRequest request, CancellationToken cancellationToken)
    {
        var scope = NormalizeRequest(request);
        IReadOnlyDictionary<string, RefundTotals>? refunds = null;
        var canShareHistory = dashboardCache != null && scope.WarehouseNo == null &&
            string.IsNullOrEmpty(scope.CashRegisterNo) && string.IsNullOrEmpty(scope.CashierCode) &&
            string.IsNullOrWhiteSpace(scope.ReceiptNumber) && scope.PromotionId == null;
        var health = new List<YeniKasaSaglikOzetItemDto>();
        var issues = new Dictionary<string, int>();
        var methods = new HashSet<(int? Id, string Code)>();
        var unknownMethods = new HashSet<(int? Id, string Code)>();
        var unknownTotal = 0m;
        var cashierSummaryCount = 0;
        var hours = Enumerable.Range(0, 24).Select(hour => new HourBucket(hour)).ToArray();

        // Receipt number duplicates and all health rules are scoped to a business day.
        // Keep only aggregates between days, even for long, sparse ranges.
        DateTime[] dates = scope.StartDate == scope.EndDate
            ? [scope.StartDate]
            : await CreateSalesQuery(scope).Select(sale => sale.ReceivedAt!.Value.Date)
                .Distinct().ToArrayAsync(cancellationToken);
        foreach (var day in dates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = (typeof(DashboardDay), day);
            var cacheable = canShareHistory && day < DateTime.Today;
            DashboardDay? daily = null;
            if (cacheable)
            {
                dashboardCache!.TryGetValue(key, out daily);
            }

            if (daily == null)
            {
                refunds ??= await LoadRefundsAsync(scope, cancellationToken);
                daily = await LoadDashboardDayAsync(scope with { StartDate = day, EndDate = day }, refunds, cancellationToken);
                if (cacheable && daily.Health.Length > 0)
                {
                    dashboardCache!.Set(key, daily, TimeSpan.FromMinutes(5));
                }
            }

            health.AddRange(daily.Health);
            cashierSummaryCount += daily.CashierSummaryCount;
            methods.UnionWith(daily.Methods);
            unknownMethods.UnionWith(daily.UnknownMethods);
            unknownTotal += daily.UnknownTotal;
            foreach (var (issue, count) in daily.Issues)
            {
                issues[issue] = issues.GetValueOrDefault(issue) + count;
            }
            foreach (var hour in daily.Hours)
            {
                hours[hour.Hour].Add(hour);
            }
        }

        var registerRisks = health.GroupBy(i => (i.WarehouseNo, i.CashRegisterNo))
            .Select(group => group.Max(i => RiskRank(i.RiskLevel))).ToArray();
        var silent = await LoadSilentRegistersAsync(scope, health, cancellationToken);
        var saleTotal = Round(health.Sum(i => i.SaleTotal));
        var paymentTotal = Round(health.Sum(i => i.PaymentTotal));
        return new YeniKasaDashboardOzetDto(
            scope.StartDate, scope.EndDate,
            health.Sum(i => i.ReceiptCount), health.Sum(i => i.ProblemReceiptCount),
            health.Sum(i => i.CriticalProblemCount), issues.Values.Sum(),
            unknownMethods.Count, issues.GetValueOrDefault("UnknownPaymentMethod"), Round((double)unknownTotal),
            methods.Count, cashierSummaryCount, registerRisks.Length,
            registerRisks.Count(level => level == RiskRank("Healthy")),
            registerRisks.Count(level => level == RiskRank("Warning")),
            registerRisks.Count(level => level == RiskRank("Critical")),
            saleTotal, paymentTotal, Round(health.Sum(i => i.DifferenceTotal)), Round(saleTotal - paymentTotal),
            health.Sum(i => i.RefundCount), Round(health.Sum(i => i.RefundTotal)), health.Max(i => i.LastSaleAt),
            issues.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new YeniKasaIssueCountDto(pair.Key, ResolveSeverity(pair.Key), pair.Value)).ToArray(),
            hours.Select(bucket => bucket.ToDto()).ToArray(), silent, SortHealth(health));
    }

    // Cache only daily aggregates. Never share a register, cashier, warehouse or receipt filter.
    private sealed record DashboardDay(
        YeniKasaSaglikOzetItemDto[] Health,
        int CashierSummaryCount,
        HashSet<(int? Id, string Code)> Methods,
        HashSet<(int? Id, string Code)> UnknownMethods,
        decimal UnknownTotal,
        Dictionary<string, int> Issues,
        YeniKasaHourlyTotalDto[] Hours);

    private async Task<DashboardDay> LoadDashboardDayAsync(
        YeniKasaAnalizRequest day, IReadOnlyDictionary<string, RefundTotals> refunds, CancellationToken cancellationToken)
    {
        var data = await LoadAnalysisDataAsync(CreateSalesQuery(day), cancellationToken, healthOnly: true);
        var items = CreateReconciliationItems(data);
        var issues = new Dictionary<string, int>();
        var hours = Enumerable.Range(0, 24).Select(hour => new HourBucket(hour)).ToArray();
        foreach (var item in items)
        {
            hours[item.ReceivedAt!.Value.Hour].Add(item);
            foreach (var issue in item.Issues)
            {
                issues[issue] = issues.GetValueOrDefault(issue) + 1;
            }
        }

        var methods = new HashSet<(int? Id, string Code)>();
        var unknownMethods = new HashSet<(int? Id, string Code)>();
        var unknownTotal = 0m;
        foreach (var row in data.Payments)
        {
            var key = (row.MethodId, row.PaymentMethodCode);
            methods.Add(key);
            if (!row.IsKnown)
            {
                unknownMethods.Add(key);
                unknownTotal += (decimal)row.Amount;
            }
        }

        return new(CreateHealthRows(items, refunds).ToArray(),
            items.DistinctBy(i => (i.WarehouseNo, i.CashRegisterNo, i.CashierCode)).Count(),
            methods, unknownMethods, unknownTotal, issues, hours.Select(h => h.ToDto()).ToArray());
    }

    private async Task<YeniKasaSilentRegisterDto[]> LoadSilentRegistersAsync(
        YeniKasaAnalizRequest scope, IReadOnlyCollection<YeniKasaSaglikOzetItemDto> health,
        CancellationToken cancellationToken)
    {
        var branches = await shopigoCiroDbContext.Branches.AsNoTracking()
            .Where(b => b.DeletedAt == null && b.DepoId > 0 &&
                        (!scope.WarehouseNo.HasValue || b.DepoId == scope.WarehouseNo))
            .Select(b => new { b.DepoId, b.Name }).ToArrayAsync(cancellationToken);
        var names = branches.GroupBy(b => b.DepoId).ToDictionary(g => g.Key, g => g.First().Name ?? "");
        if (names.Count == 0)
        {
            return [];
        }

        var registered = await furpaDbContext.CashRegistryDetails.AsNoTracking()
            .Where(r => r.CashRegisterNo > 0 && (!scope.WarehouseNo.HasValue || r.BranchNo == scope.WarehouseNo) &&
                furpaDbContext.BranchRegisterDevices.Any(d => d.BranchNo == r.BranchNo &&
                    d.CashRegisterNo == r.CashRegisterNo && d.SerialNumber != null && d.SerialNumber.StartsWith("PAV")))
            .Select(r => new { r.BranchNo, r.CashRegisterNo }).Distinct()
            .OrderBy(r => r.BranchNo).ThenBy(r => r.CashRegisterNo).ToArrayAsync(cancellationToken);

        // A missing receipt under a specific cashier, receipt or promotion filter says nothing
        // about register activity. In that case check sales at register scope only.
        var active = health.Select(i => (i.WarehouseNo, i.CashRegisterNo)).ToHashSet();
        if (!string.IsNullOrEmpty(scope.CashierCode) || !string.IsNullOrWhiteSpace(scope.ReceiptNumber) ||
            scope.PromotionId.HasValue)
        {
            var sales = await CreateSalesQuery(scope with { CashierCode = null, ReceiptNumber = null, PromotionId = null })
                .Select(s => new { s.Subeno, s.Kasano }).Distinct().ToArrayAsync(cancellationToken);
            active.UnionWith(sales.Select(s => (ParseInt(s.Subeno), NormalizeCode(s.Kasano))));
        }

        return registered.Where(r => names.ContainsKey(r.BranchNo))
            .Select(r => new YeniKasaSilentRegisterDto(r.BranchNo, names[r.BranchNo],
                r.CashRegisterNo.ToString(CultureInfo.InvariantCulture)))
            .Where(r => (string.IsNullOrEmpty(scope.CashRegisterNo) || r.CashRegisterNo == scope.CashRegisterNo) &&
                        !active.Contains((r.WarehouseNo, r.CashRegisterNo)))
            .ToArray();
    }

    private sealed record RefundTotals(int Count, double Total);

    private async Task<Dictionary<string, RefundTotals>> LoadRefundsAsync(
        YeniKasaAnalizRequest scope, CancellationToken cancellationToken)
    {
        // Same relationship as fis-detay. Date and employee filters belong to the original sale.
        var ids = CreateSalesQuery(scope).Where(s => s.Uuid != null && s.Uuid != "").Select(s => s.Uuid);
        var rows = await shopigoCiroDbContext.SaleRefunds.AsNoTracking()
            .Where(r => r.DeletedAt == null && r.SaleUuid != null && ids.Contains(r.SaleUuid))
            .GroupBy(r => r.SaleUuid!)
            .Select(g => new { Id = g.Key, Count = g.Count(), Total = g.Sum(r => r.TotalRefundAmount ?? 0d) })
            .ToArrayAsync(cancellationToken);
        return rows.ToDictionary(r => r.Id, r => new RefundTotals(r.Count, r.Total), StringComparer.OrdinalIgnoreCase);
    }

    private static RefundTotals SumRefunds(IReadOnlyDictionary<string, RefundTotals> refunds, IEnumerable<string> ids)
    {
        var count = 0;
        var total = 0d;
        foreach (var id in ids)
        {
            if (refunds.TryGetValue(id, out var row))
            {
                count += row.Count;
                total += row.Total;
            }
        }
        return new(count, Round(total));
    }

    private sealed class HourBucket(int hour)
    {
        private int count;
        private int problems;
        private double sale;
        private double payment;

        internal void Add(YeniKasaFisMutabakatItemDto item)
        {
            count++;
            if (item.Issues.Count != 0) problems++;
            sale += item.SaleTotal;
            payment += item.PaymentTotal;
        }

        internal void Add(YeniKasaHourlyTotalDto bucket)
        {
            count += bucket.ReceiptCount;
            problems += bucket.ProblemReceiptCount;
            sale += bucket.SaleTotal;
            payment += bucket.PaymentTotal;
        }

        internal YeniKasaHourlyTotalDto ToDto() => new(hour, count, problems, Round(sale), Round(payment));
    }
}
