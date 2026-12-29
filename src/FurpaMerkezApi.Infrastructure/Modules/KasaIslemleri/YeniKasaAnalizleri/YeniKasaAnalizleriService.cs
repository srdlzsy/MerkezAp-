using System.Globalization;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.YeniKasaAnalizleri;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.YeniKasaAnalizleri;

public sealed partial class YeniKasaAnalizleriService(
    ShopigoCiroDbContext shopigoCiroDbContext,
    MikroDbContext mikroDbContext,
    FurpaDbContext furpaDbContext,
    IMemoryCache? dashboardCache = null)
    : IYeniKasaAnalizleriService
{
    private const string CompletedReceivedSaleStatus = "4";
    private const string CheckVoucherMethodCode = "CEK";
    private const string CheckVoucherMethodName = "Hediye / Alışveriş Çeki";
    private const int MaxTake = 2000;

    public async Task<IReadOnlyCollection<YeniKasaCiroOzetItemDto>> GetCiroOzetiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeRequest(request);
        var data = await LoadAnalysisDataAsync(normalized, cancellationToken);
        var refunds = await LoadRefundsAsync(normalized, cancellationToken);

        return data.Receipts
            .GroupBy(receipt => new
            {
                receipt.BusinessDate,
                receipt.WarehouseNo,
                receipt.CashRegisterNo,
                receipt.CashierCode
            })
            .Select(grouped =>
            {
                var saleUuids = grouped
                    .Select(item => item.Uuid)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var itemTotals = SumItems(data.ItemTotalsBySaleUuid, saleUuids);
                var paymentTotals = SumPayments(data.PaymentTotalsBySaleUuid, saleUuids);
                var refund = SumRefunds(refunds, saleUuids);
                data.BranchNames.TryGetValue(grouped.Key.WarehouseNo, out var branchName);
                data.EmployeeNames.TryGetValue(grouped.Key.CashierCode, out var cashierName);
                var saleTotal = Round(grouped.Sum(item => item.SaleTotal));
                var paymentTotal = Round(paymentTotals.TotalAmount);

                return new YeniKasaCiroOzetItemDto(
                    grouped.Key.BusinessDate,
                    grouped.Key.WarehouseNo,
                    branchName ?? string.Empty,
                    grouped.Key.CashRegisterNo,
                    grouped.Key.CashierCode,
                    cashierName ?? string.Empty,
                    grouped.Sum(item => item.SaleRowCount),
                    grouped.Count(),
                    itemTotals.LineCount,
                    Math.Round(itemTotals.Quantity, 3, MidpointRounding.AwayFromZero),
                    saleTotal,
                    paymentTotals.LineCount,
                    paymentTotal,
                    Round(saleTotal - paymentTotal),
                    grouped.Min(item => item.FirstReceivedAt),
                    grouped.Max(item => item.LastReceivedAt), refund.Count, refund.Total);
            })
            .OrderBy(item => item.BusinessDate)
            .ThenBy(item => item.WarehouseNo)
            .ThenBy(item => item.CashRegisterNo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.CashierCode, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<IReadOnlyCollection<YeniKasaKasaOzetItemDto>> GetKasaOzetiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeRequest(request);
        var data = await LoadAnalysisDataAsync(CreateSalesQuery(normalized), cancellationToken, kasaOnly: true);
        var refunds = await LoadRefundsAsync(normalized, cancellationToken);

        return data.Receipts
            .GroupBy(receipt => new
            {
                receipt.BusinessDate,
                receipt.WarehouseNo,
                receipt.CashRegisterNo
            })
            .Select(grouped =>
            {
                var saleUuids = grouped
                    .Select(item => item.Uuid)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var paymentTotals = SumPayments(data.PaymentTotalsBySaleUuid, saleUuids);
                var refund = SumRefunds(refunds, saleUuids);
                data.BranchNames.TryGetValue(grouped.Key.WarehouseNo, out var branchName);
                var saleTotal = Round(grouped.Sum(item => item.SaleTotal));
                var paymentTotal = Round(paymentTotals.TotalAmount);

                return new YeniKasaKasaOzetItemDto(
                    grouped.Key.BusinessDate,
                    grouped.Key.WarehouseNo,
                    branchName ?? string.Empty,
                    grouped.Key.CashRegisterNo,
                    grouped.Sum(item => item.SaleRowCount),
                    grouped.Count(),
                    saleTotal,
                    paymentTotal,
                    Round(paymentTotals.CashTotal),
                    Round(paymentTotals.CreditCardTotal),
                    Round(paymentTotals.GiftCardTotal),
                    Round(paymentTotals.OtherTotal),
                    Round(paymentTotals.UnknownTotal),
                    Round(paymentTotals.NoneTotal),
                    Round(saleTotal - paymentTotal),
                    grouped
                        .Select(item => item.CashierCode)
                        .Where(value => !string.IsNullOrWhiteSpace(value))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Count(),
                    grouped.Max(item => item.LastReceivedAt),
                    paymentTotals.OnlineTotal,
                    paymentTotals.StoreCardTotal, refund.Count, refund.Total);
            })
            .OrderBy(item => item.BusinessDate)
            .ThenBy(item => item.WarehouseNo)
            .ThenBy(item => item.CashRegisterNo, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<IReadOnlyCollection<YeniKasaFisMutabakatItemDto>> GetFisMutabakatiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken)
    {
        var normalizedRequest = NormalizeRequest(request);
        var data = await LoadAnalysisDataAsync(CreateSalesQuery(normalizedRequest), cancellationToken, paymentSummary: true);
        var items = CreateReconciliationItems(data);

        if (normalizedRequest.OnlyProblematic)
        {
            items = items
                .Where(item => item.Issues.Count > 0)
                .ToArray();
        }

        return items
            .OrderByDescending(item => item.Issues.Count)
            .ThenByDescending(item => Math.Abs(item.SalePaymentDifference))
            .ThenBy(item => item.BusinessDate)
            .ThenBy(item => item.WarehouseNo)
            .ThenBy(item => item.CashRegisterNo, StringComparer.OrdinalIgnoreCase)
            .Take(normalizedRequest.Take)
            .ToArray();
    }

    public async Task<IReadOnlyCollection<YeniKasaAnomalyItemDto>> GetAnomalilerAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken)
    {
        var normalizedRequest = NormalizeRequest(request);
        var data = await LoadAnalysisDataAsync(normalizedRequest, cancellationToken);
        var anomalies = new List<YeniKasaAnomalyItemDto>();

        foreach (var item in CreateReconciliationItems(data).Where(item => item.Issues.Count > 0))
        {
            foreach (var issue in item.Issues)
            {
                anomalies.Add(new YeniKasaAnomalyItemDto(
                    issue,
                    ResolveSeverity(issue),
                    item.BusinessDate,
                    item.WarehouseNo,
                    item.WarehouseName,
                    item.CashRegisterNo,
                    item.CashierCode,
                    item.Uuid,
                    item.ReceiptNumber,
                    item.SaleTotal,
                    item.PaymentTotal,
                    issue == "SaleLineTotalMismatch" ? item.SaleLineDifference : item.SalePaymentDifference,
                    ResolveIssueDescription(issue, item)));
            }
        }

        return anomalies
            .OrderBy(item => SeverityRank(item.Severity))
            .ThenBy(item => item.BusinessDate)
            .ThenBy(item => item.WarehouseNo)
            .Take(normalizedRequest.Take)
            .ToArray();
    }

    public async Task<IReadOnlyCollection<YeniKasaPaymentMethodItemDto>> GetOdemeTipleriAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken)
    {
        var saleUuids = await CreateSalesQuery(NormalizeRequest(request))
            .Where(sale => sale.Uuid != null && sale.Uuid != "")
            .Select(sale => sale.Uuid!)
            .Distinct()
            .ToArrayAsync(cancellationToken);
        var payments = await LoadPaymentsAsync(saleUuids, cancellationToken);

        return payments
            .GroupBy(payment => (payment.PaymentMethodCode, payment.MethodId))
            .Select(grouped =>
            {
                var first = grouped.First();
                var paymentMethod = first.Method;
                var category = first.Category;
                var amount = Round(grouped.Sum(item => item.Amount));

                return new YeniKasaPaymentMethodItemDto(
                    first.PaymentMethodCode,
                    first.Name,
                    category.ToString(),
                    first.MethodId,
                    paymentMethod?.PavoMediator,
                    paymentMethod?.PavoType,
                    grouped.Count(),
                    amount,
                    first.IsKnown,
                    grouped.Select(item => item.SaleUuid).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    category == PaymentCategory.None ? 0d : amount);
            })
            .OrderBy(item => item.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.PaymentMethodName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<IReadOnlyCollection<YeniKasaSaglikOzetItemDto>> GetSaglikOzetiAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeRequest(request);
        var data = await LoadAnalysisDataAsync(CreateSalesQuery(normalized), cancellationToken, healthOnly: true);
        var refunds = await LoadRefundsAsync(normalized, cancellationToken);
        return SortHealth(CreateHealthRows(CreateReconciliationItems(data), refunds));
    }

    private static IEnumerable<YeniKasaSaglikOzetItemDto> CreateHealthRows(
        IEnumerable<YeniKasaFisMutabakatItemDto> items, IReadOnlyDictionary<string, RefundTotals> refunds) =>
        items.GroupBy(item => new
            {
                item.BusinessDate,
                item.WarehouseNo,
                item.WarehouseName,
                item.CashRegisterNo
            })
            .Select(grouped =>
            {
                var rows = grouped.ToArray();
                var refund = SumRefunds(refunds, rows.Select(item => item.Uuid).Distinct(StringComparer.OrdinalIgnoreCase));
                var problemReceiptCount = rows.Count(item => item.Issues.Count > 0);
                var criticalProblemCount = rows.Count(item => item.Issues.Any(issue => ResolveSeverity(issue) == "High"));
                var saleTotal = Round(rows.Sum(item => item.SaleTotal));
                var paymentTotal = Round(rows.Sum(item => item.PaymentTotal));
                var differenceTotal = Round(rows.Sum(item => Math.Abs(item.SalePaymentDifference)));
                var topIssues = rows
                    .SelectMany(item => item.Issues)
                    .GroupBy(issue => issue, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(issueGroup => issueGroup.Count())
                    .ThenBy(issueGroup => issueGroup.Key, StringComparer.OrdinalIgnoreCase)
                    .Take(5)
                    .Select(issueGroup => issueGroup.Key)
                    .ToArray();

                return new YeniKasaSaglikOzetItemDto(
                    grouped.Key.BusinessDate,
                    grouped.Key.WarehouseNo,
                    grouped.Key.WarehouseName,
                    grouped.Key.CashRegisterNo,
                    rows.Length,
                    problemReceiptCount,
                    criticalProblemCount,
                    saleTotal,
                    paymentTotal,
                    differenceTotal,
                    rows.Max(item => item.ReceivedAt),
                    ResolveRiskLevel(problemReceiptCount, criticalProblemCount, differenceTotal),
                    topIssues, refund.Count, refund.Total);
            });

    private static YeniKasaSaglikOzetItemDto[] SortHealth(IEnumerable<YeniKasaSaglikOzetItemDto> rows) =>
        rows.OrderByDescending(item => RiskRank(item.RiskLevel))
            .ThenBy(item => item.BusinessDate)
            .ThenBy(item => item.WarehouseNo)
            .ThenBy(item => item.CashRegisterNo, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public async Task<YeniKasaFisDetayDto?> GetFisDetayiAsync(
        YeniKasaFisDetayRequest request,
        CancellationToken cancellationToken)
    {
        var normalizedRequest = NormalizeFisDetayRequest(request);
        var query = CreateFisDetaySalesQuery(normalizedRequest);
        var data = await LoadAnalysisDataAsync(query.OrderBy(sale => sale.Id).Take(2), cancellationToken, detail: true);
        var sales = data.Sales;
        if (sales.Count == 0)
        {
            return null;
        }

        var saleItems = data.SaleItems;
        var rawPayments = data.Payments;
        var sale = sales.Single();
        var uuid = sale.Uuid;
        var refunds = string.IsNullOrWhiteSpace(uuid)
            ? Array.Empty<YeniKasaFisIadeDto>()
            : await shopigoCiroDbContext.SaleRefunds.AsNoTracking()
                .Where(row => row.DeletedAt == null && row.SaleUuid == uuid)
                .OrderByDescending(row => row.ReceivedAt)
                .Select(row => new YeniKasaFisIadeDto(
                    row.Uuid, row.ReceiptNumber, row.ReceivedAt, row.TotalRefundAmount ?? 0d))
                .ToArrayAsync(cancellationToken);
        // UUID ile açılan fişte de aynı gün, şube ve kasadaki numara tekrarını göster.
        var duplicateNumber = !string.IsNullOrWhiteSpace(sale.ReceiptNumber) &&
            await shopigoCiroDbContext.ReceivedSales.AsNoTracking().AnyAsync(other =>
                other.Id != sale.Id && other.DeletedAt == null && other.Status == CompletedReceivedSaleStatus &&
                other.ReceivedAt >= sale.BusinessDate && other.ReceivedAt < sale.BusinessDate.AddDays(1) &&
                other.Subeno == sale.WarehouseCode && other.Kasano == sale.CashRegisterNo &&
                other.ReceiptNumber == sale.ReceiptNumber, cancellationToken);
        var reconciliationItems = CreateReconciliationItems(data, duplicateNumber)
            .OrderBy(item => item.BusinessDate)
            .ThenBy(item => item.WarehouseNo)
            .ThenBy(item => item.CashRegisterNo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.CashierCode, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var firstReceipt = reconciliationItems.FirstOrDefault();
        var saleTotal = Round(reconciliationItems.Sum(item => item.SaleTotal));
        var productLineTotal = Round(saleItems.Sum(item => item.TotalPrice));
        var paymentTotal = Round(data.PaymentTotalsBySaleUuid.Values.Sum(item => item.TotalAmount));
        var issues = reconciliationItems
            .SelectMany(item => item.Issues)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new YeniKasaFisDetayDto(
            FirstNonEmpty(new[] { firstReceipt?.Uuid }.Concat(sales.Select(item => item.Uuid)).ToArray()),
            FirstNonEmpty(new[] { firstReceipt?.ReceiptNumber }.Concat(sales.Select(item => item.ReceiptNumber)).ToArray()),
            firstReceipt?.BusinessDate,
            firstReceipt?.WarehouseNo ?? 0,
            firstReceipt?.WarehouseName ?? string.Empty,
            firstReceipt?.CashRegisterNo ?? string.Empty,
            firstReceipt?.CashierCode ?? string.Empty,
            firstReceipt?.CashierName ?? string.Empty,
            saleTotal,
            productLineTotal,
            paymentTotal,
            Round(saleTotal - paymentTotal),
            reconciliationItems.Single().SaleLineDifference,
            issues.Length == 0 ? "OK" : "Problem",
            issues,
            reconciliationItems,
            sales
                .OrderBy(item => item.ReceivedAt)
                .ThenBy(item => item.Id)
                .Select(item => new YeniKasaFisSatisSatiriDto(
                    item.Id,
                    item.Uuid,
                    item.ReceiptNumber,
                    item.ReceivedAt,
                    item.WarehouseNo,
                    item.WarehouseCode,
                    item.CashRegisterNo,
                    item.CashierCode,
                    item.SaleTotal,
                    item.RemainingAmount,
                    item.MarketId,
                    item.Status,
                    item.DocumentNo,
                    item.InvoiceNo,
                    item.DeviceSerialNo))
                .ToArray(),
            saleItems
                .OrderBy(item => item.Id)
                .Select(item => new YeniKasaFisUrunSatiriDto(
                    item.Id,
                    item.SaleUuid,
                    item.Quantity,
                    item.TotalPrice,
                    item.InventoryCode,
                    item.InventoryName,
                    item.Barcode,
                    item.UnitPrice))
                .ToArray(),
            rawPayments
                .OrderBy(item => item.Id)
                .Select(item =>
                {
                    var paymentMethod = item.Method;
                    var category = item.Category;

                    return new YeniKasaFisOdemeSatiriDto(
                        item.Id,
                        item.SaleUuid,
                        item.PaymentMethodCode,
                        item.Name,
                        category.ToString(),
                        paymentMethod?.Id ?? item.PaymentMethodId,
                        paymentMethod?.PavoMediator,
                        paymentMethod?.PavoType,
                        item.Amount,
                        category != PaymentCategory.None);
                })
                .ToArray(),
            refunds,
            sale.PromotionId,
            firstReceipt?.PromotionDiscount ?? 0d);
    }

    private Task<AnalysisData> LoadAnalysisDataAsync(
        YeniKasaAnalizRequest request,
        CancellationToken cancellationToken) =>
        LoadAnalysisDataAsync(CreateSalesQuery(request), cancellationToken);

    private async Task<AnalysisData> LoadAnalysisDataAsync(
        IQueryable<Persistence.Shopigo.Models.ShopigoReceivedSale> query,
        CancellationToken cancellationToken,
        bool detail = false,
        bool kasaOnly = false,
        bool paymentSummary = false,
        bool healthOnly = false)
    {
        var sales = await query
            .Select(sale => new SaleRow(
                sale.Id,
                sale.Uuid ?? string.Empty,
                sale.ReceiptNumber ?? string.Empty,
                sale.Subeno ?? string.Empty,
                sale.Kasano ?? string.Empty,
                sale.InitiatedBy ?? string.Empty,
                sale.ReceivedAt!.Value,
                sale.TotalPrice ?? 0d,
                sale.PromotionId, sale.OriginalPrice, sale.Discount ?? 0d,
                sale.RemainingAmount ?? 0d,
                sale.MarketId ?? string.Empty,
                sale.Status ?? string.Empty,
                detail ? sale.DocumentNo : null,
                detail ? sale.InvoiceNo : null,
                detail ? sale.CihazSeriNo : null))
            .ToListAsync(cancellationToken);
        if (detail && sales.Count > 1)
        {
            throw new ArgumentException("Aynı numarada birden fazla fiş var. Lütfen fişi UUID ile seçin.");
        }

        var receipts = CreateReceipts(sales);
        var saleUuids = receipts
            .Select(receipt => receipt.Uuid)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        // Büyük günlerde UUID listesini her 1.000 fişte tekrar SQL Server'a göndermeyelim.
        var scopedUuids = healthOnly && saleUuids.Length > 1000
            ? query.Where(sale => sale.Uuid != null && sale.Uuid != "").Select(sale => sale.Uuid!)
            : null;
        var saleItems = kasaOnly
            ? Array.Empty<SaleItemRow>()
            : await LoadSaleItemsAsync(saleUuids, cancellationToken, detail, scopedUuids);
        var payments = await LoadPaymentsAsync(saleUuids, cancellationToken, scopedUuids);
        if (scopedUuids != null)
        {
            // A sale arriving between the header and payment queries belongs in the next refresh.
            var loaded = saleUuids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            payments = payments.Where(row => loaded.Contains(row.SaleUuid)).ToArray();
        }
        var warehouseNos = receipts
            .Select(item => item.WarehouseNo)
            .Where(value => value > 0)
            .Distinct()
            .ToArray();
        var branchNames = await LoadBranchNamesAsync(warehouseNos, cancellationToken);
        var employeeNames = kasaOnly || healthOnly
            ? new Dictionary<string, string>()
            : await LoadEmployeeNamesAsync(receipts.Select(item => item.CashierCode), cancellationToken);
        var itemTotalsBySaleUuid = saleItems
            .GroupBy(item => item.SaleUuid, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                grouped => grouped.Key,
                grouped => new ItemTotals(
                    grouped.Sum(item => item.LineCount),
                    decimal.ToDouble(grouped.Sum(item => item.Quantity)),
                    Round(grouped.Sum(item => item.TotalPrice))),
                StringComparer.OrdinalIgnoreCase);
        var paymentTotalsBySaleUuid = payments
            .GroupBy(item => item.SaleUuid, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                grouped => grouped.Key,
                grouped => ToPaymentTotals(grouped, detail || paymentSummary),
                StringComparer.OrdinalIgnoreCase);

        return new AnalysisData(
            sales,
            receipts,
            saleItems,
            payments,
            itemTotalsBySaleUuid,
            paymentTotalsBySaleUuid,
            branchNames,
            employeeNames);
    }

    private IQueryable<Persistence.Shopigo.Models.ShopigoReceivedSale> CreateSalesQuery(
        YeniKasaAnalizRequest request)
    {
        var query = shopigoCiroDbContext.ReceivedSales.AsNoTracking()
            .Where(sale =>
                sale.DeletedAt == null &&
                sale.Status == CompletedReceivedSaleStatus &&
                sale.ReceivedAt.HasValue &&
                sale.ReceivedAt.Value >= request.StartDate &&
                sale.ReceivedAt.Value < request.EndDate.AddDays(1));

        if (request.WarehouseNo.HasValue)
        {
            var warehouseCode = request.WarehouseNo.Value.ToString(CultureInfo.InvariantCulture);
            query = query.Where(sale => sale.Subeno == warehouseCode);
        }

        if (!string.IsNullOrWhiteSpace(request.CashRegisterNo))
        {
            var cashRegisterNo = NormalizeCode(request.CashRegisterNo);
            query = query.Where(sale => sale.Kasano == cashRegisterNo);
        }

        if (!string.IsNullOrWhiteSpace(request.CashierCode))
        {
            var cashierCode = NormalizeCode(request.CashierCode);
            query = query.Where(sale => sale.InitiatedBy == cashierCode);
        }

        if (request.PromotionId.HasValue)
        {
            query = query.Where(sale => sale.PromotionId == request.PromotionId);
        }

        if (!string.IsNullOrWhiteSpace(request.ReceiptNumber))
        {
            var value = request.ReceiptNumber.Trim();
            query = query.Where(sale => sale.ReceiptNumber == value || sale.Uuid == value);
        }

        return query;
    }

    private IQueryable<Persistence.Shopigo.Models.ShopigoReceivedSale> CreateFisDetaySalesQuery(
        YeniKasaFisDetayRequest request)
    {
        var query = shopigoCiroDbContext.ReceivedSales.AsNoTracking()
            .Where(sale =>
                sale.DeletedAt == null &&
                sale.Status == CompletedReceivedSaleStatus &&
                sale.ReceivedAt.HasValue);

        if (!string.IsNullOrWhiteSpace(request.Uuid))
        {
            var uuid = NormalizeCode(request.Uuid);
            if (request.WarehouseNo.HasValue)
            {
                var scope = request.WarehouseNo.Value.ToString(CultureInfo.InvariantCulture);
                query = query.Where(sale => sale.Subeno == scope);
            }

            return query.Where(sale => sale.Uuid == uuid);
        }

        var businessDate = request.BusinessDate!.Value.Date;
        var warehouseCode = request.WarehouseNo!.Value.ToString(CultureInfo.InvariantCulture);
        var cashRegisterNo = NormalizeCode(request.CashRegisterNo);
        var receiptNumber = NormalizeCode(request.ReceiptNumber);

        return query.Where(sale =>
            sale.ReceivedAt!.Value >= businessDate &&
            sale.ReceivedAt.Value < businessDate.AddDays(1) &&
            sale.Subeno == warehouseCode &&
            sale.Kasano == cashRegisterNo &&
            sale.ReceiptNumber == receiptNumber);
    }

    private async Task<IReadOnlyCollection<SaleItemRow>> LoadSaleItemsAsync(
        IReadOnlyCollection<string> saleUuids,
        CancellationToken cancellationToken,
        bool detail,
        IQueryable<string>? scopedUuids)
    {
        var rows = new List<SaleItemRow>();
        foreach (var chunk in SaleBatches(saleUuids, scopedUuids))
        {
            var valid = shopigoCiroDbContext.SaleItems.AsNoTracking()
                .Where(item => item.DeletedAt == null && item.Refunded == 0 && item.SaleUuid != null);
            var query = scopedUuids != null
                ? valid.Where(item => scopedUuids.Contains(item.SaleUuid!))
                : valid.Where(item => chunk.Contains(item.SaleUuid!));

            if (detail)
            {
                rows.AddRange(await query.Select(item => new SaleItemRow(
                    item.Id, item.SaleUuid!, item.Quantity ?? 0m, item.TotalPrice ?? 0d,
                    1, item.InventoryCode, item.InventoryName, item.Barcode, item.UnitPrice))
                    .ToListAsync(cancellationToken));
            }
            else
            {
                rows.AddRange(await query.GroupBy(item => item.SaleUuid)
                    .Select(group => new SaleItemRow(
                        0, group.Key!, group.Sum(item => item.Quantity ?? 0m),
                        group.Sum(item => item.TotalPrice ?? 0d), group.Count(), null, null, null, null))
                    .ToListAsync(cancellationToken));
            }
        }

        return rows;
    }

    private static IEnumerable<string[]> SaleBatches(IReadOnlyCollection<string> ids, IQueryable<string>? scopedUuids) =>
        scopedUuids == null ? ids.Chunk(1000) : [Array.Empty<string>()];

    private async Task<IReadOnlyCollection<PaymentRow>> LoadPaymentsAsync(
        IReadOnlyCollection<string> saleUuids,
        CancellationToken cancellationToken,
        IQueryable<string>? scopedUuids = null)
    {
        var rows = new List<PaymentRow>();

        foreach (var chunk in SaleBatches(saleUuids, scopedUuids))
        {
            var valid = shopigoCiroDbContext.Payments.AsNoTracking()
                .Where(payment => payment.DeletedAt == null && payment.Refunded == 0 && payment.SaleUuid != null);
            var query = scopedUuids != null
                ? valid.Where(payment => scopedUuids.Contains(payment.SaleUuid!))
                : valid.Where(payment => chunk.Contains(payment.SaleUuid!));
            var chunkRows = await query
                .Select(payment => new
                {
                    payment.Id,
                    SaleUuid = payment.SaleUuid ?? string.Empty,
                    PaymentMethodCode = payment.PaymentMethod ?? string.Empty,
                    Amount = payment.Amount ?? 0d,
                    payment.PaymentMethodId,
                    payment.CekNo
                })
                .ToListAsync(cancellationToken);
            rows.AddRange(chunkRows.Select(payment =>
            {
                var code = payment.PaymentMethodCode.Trim();
                var isCheckVoucher = !(payment.PaymentMethodId is > 0) &&
                                     (code.Length == 0 || code == "0") &&
                                     !string.IsNullOrWhiteSpace(payment.CekNo);

                return new PaymentRow(
                    payment.Id,
                    payment.SaleUuid,
                    isCheckVoucher ? CheckVoucherMethodCode : code,
                    payment.Amount,
                    payment.PaymentMethodId,
                    isCheckVoucher);
            }));
        }

        if (rows.Count == 0)
        {
            return rows;
        }

        // Eski fişler pasif yöntemlere bağlı olabilir. Aracı kodu tek başına kanalı belirlemez.
        var methods = await shopigoCiroDbContext.PaymentMethods.AsNoTracking()
            .Select(method => new PaymentMethodInfo(
                method.Id, method.Name ?? string.Empty, method.PavoType, method.PavoMediator))
            .ToListAsync(cancellationToken);
        var byId = methods.ToDictionary(method => method.Id);
        var uniqueMediators = methods.GroupBy(method => method.PavoMediator)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());

        foreach (var row in rows)
        {
            if (row.IsCheckVoucher)
            {
                continue;
            }

            if (row.PaymentMethodId is > 0)
            {
                row.Method = byId.GetValueOrDefault(row.PaymentMethodId.Value);
            }
            else if (int.TryParse(row.PaymentMethodCode, out var mediator))
            {
                row.Method = uniqueMediators.GetValueOrDefault(mediator);
            }
        }

        return rows;
    }

    private async Task<IReadOnlyDictionary<int, string>> LoadBranchNamesAsync(
        IReadOnlyCollection<int> warehouseNos,
        CancellationToken cancellationToken)
    {
        if (warehouseNos.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        var shopigoRows = await shopigoCiroDbContext.Branches.AsNoTracking()
            .Where(branch => branch.DeletedAt == null && warehouseNos.Contains(branch.DepoId))
            .Select(branch => new
            {
                branch.DepoId,
                branch.Name
            })
            .ToListAsync(cancellationToken);
        var lookup = shopigoRows
            .GroupBy(item => item.DepoId)
            .ToDictionary(
                grouped => grouped.Key,
                grouped => FirstNonEmpty(grouped.Select(item => item.Name).ToArray()));
        var missingWarehouseNos = warehouseNos
            .Where(item => !lookup.ContainsKey(item))
            .ToArray();

        if (missingWarehouseNos.Length == 0)
        {
            return lookup;
        }

        var mikroRows = await mikroDbContext.DEPOLARs.AsNoTracking()
            .Where(warehouse => warehouse.dep_no.HasValue && missingWarehouseNos.Contains(warehouse.dep_no.Value))
            .Select(warehouse => new
            {
                WarehouseNo = warehouse.dep_no!.Value,
                warehouse.dep_adi
            })
            .ToListAsync(cancellationToken);

        foreach (var row in mikroRows)
        {
            lookup[row.WarehouseNo] = row.dep_adi ?? string.Empty;
        }

        return lookup;
    }

    private async Task<IReadOnlyDictionary<string, string>> LoadEmployeeNamesAsync(
        IEnumerable<string> cashierCodes,
        CancellationToken cancellationToken)
    {
        var normalizedCodes = cashierCodes
            .Select(NormalizeCode)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (normalizedCodes.Length == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        var rows = await shopigoCiroDbContext.Employees.AsNoTracking()
            .Where(employee =>
                employee.DeletedAt == null &&
                employee.Code != null &&
                normalizedCodes.Contains(employee.Code))
            .Select(employee => new
            {
                employee.Code,
                employee.Name,
                employee.Surname
            })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => NormalizeCode(row.Code), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                grouped => grouped.Key,
                grouped => string.Join(
                    " ",
                    new[]
                    {
                        FirstNonEmpty(grouped.Select(item => item.Name).ToArray()),
                        FirstNonEmpty(grouped.Select(item => item.Surname).ToArray())
                    }.Where(value => !string.IsNullOrWhiteSpace(value))),
                StringComparer.OrdinalIgnoreCase);
    }

    private static IReadOnlyCollection<ReceiptRow> CreateReceipts(IReadOnlyCollection<SaleRow> sales) =>
        sales
            .GroupBy(sale => new
            {
                sale.BusinessDate,
                sale.WarehouseCode,
                sale.CashRegisterNo,
                sale.CashierCode,
                SaleKey = ResolveSaleKey(sale)
            })
            .Select(grouped => new ReceiptRow(
                grouped.Key.BusinessDate,
                ParseInt(grouped.Key.WarehouseCode),
                grouped.Key.WarehouseCode,
                NormalizeCode(grouped.Key.CashRegisterNo),
                NormalizeCode(grouped.Key.CashierCode),
                grouped.Key.SaleKey,
                FirstNonEmpty(grouped.Select(item => item.Uuid).ToArray()),
                FirstNonEmpty(grouped.Select(item => item.ReceiptNumber).ToArray()),
                grouped.Count(),
                Round(grouped.Max(item => item.SaleTotal)),
                grouped.First().PromotionId,
                grouped.First().OriginalPrice,
                Round(grouped.First().Discount),
                grouped.Min(item => item.ReceivedAt),
                grouped.Max(item => item.ReceivedAt)))
            .ToArray();

    private static IReadOnlyCollection<YeniKasaFisMutabakatItemDto> CreateReconciliationItems(
        AnalysisData data, bool duplicateNumber = false)
    {
        var duplicateNumbers = data.Receipts
            .Where(row => !string.IsNullOrWhiteSpace(row.ReceiptNumber))
            .GroupBy(row => (row.BusinessDate, row.WarehouseNo, row.CashRegisterNo, row.ReceiptNumber))
            .Where(group => group.Count() > 1)
            .SelectMany(group => group)
            .ToHashSet();

        return data.Receipts
            .Select(receipt =>
            {
                data.BranchNames.TryGetValue(receipt.WarehouseNo, out var branchName);
                data.EmployeeNames.TryGetValue(receipt.CashierCode, out var cashierName);
                data.ItemTotalsBySaleUuid.TryGetValue(receipt.Uuid, out var itemTotals);
                data.PaymentTotalsBySaleUuid.TryGetValue(receipt.Uuid, out var paymentTotals);
                itemTotals ??= ItemTotals.Empty;
                paymentTotals ??= PaymentTotals.Empty;
                var salePaymentDifference = Round(receipt.SaleTotal - paymentTotals.TotalAmount);
                // Brüt satırlarda başlık indirimini bir kez uygula. Net satırlardan tekrar düşme.
                var discount = receipt.PromotionId is > 0 && receipt.Discount > 0 ? receipt.Discount : 0d;
                var grossLines = discount > 0 && itemTotals.LineCount > 0 &&
                    receipt.OriginalPrice is double original && AmountsMatch(original, itemTotals.TotalAmount) &&
                    !AmountsMatch(receipt.SaleTotal, itemTotals.TotalAmount);
                var saleLineDifference = Round(receipt.SaleTotal - itemTotals.TotalAmount + (grossLines ? discount : 0d));
                var issues = ResolveReceiptIssues(
                    receipt,
                    itemTotals,
                    paymentTotals,
                    salePaymentDifference,
                    saleLineDifference,
                    duplicateNumber || duplicateNumbers.Contains(receipt));

                return new YeniKasaFisMutabakatItemDto(
                    receipt.BusinessDate,
                    receipt.WarehouseNo,
                    branchName ?? string.Empty,
                    receipt.CashRegisterNo,
                    receipt.CashierCode,
                    cashierName ?? string.Empty,
                    receipt.Uuid,
                    receipt.ReceiptNumber,
                    receipt.SaleRowCount,
                    itemTotals.LineCount,
                    paymentTotals.LineCount,
                    receipt.SaleTotal,
                    Round(itemTotals.TotalAmount),
                    Round(paymentTotals.TotalAmount),
                    salePaymentDifference,
                    saleLineDifference,
                    issues.Count == 0 ? "OK" : "Problem",
                    issues,
                    receipt.LastReceivedAt,
                    paymentTotals.Summary,
                    paymentTotals.MethodCount,
                    receipt.PromotionId,
                    discount);
            })
            .ToArray();
    }

    private static IReadOnlyCollection<string> ResolveReceiptIssues(
        ReceiptRow receipt,
        ItemTotals itemTotals,
        PaymentTotals paymentTotals,
        double salePaymentDifference,
        double saleLineDifference,
        bool duplicateNumber)
    {
        var issues = new List<string>();
        if (duplicateNumber)
        {
            issues.Add("DuplicateReceiptNumber");
        }

        if (paymentTotals.HasUnknownMethod)
        {
            issues.Add("UnknownPaymentMethod");
        }


        if (string.IsNullOrWhiteSpace(receipt.Uuid))
        {
            issues.Add("MissingUuid");
        }

        if (receipt.WarehouseNo <= 0)
        {
            issues.Add("MissingWarehouseMapping");
        }

        if (string.IsNullOrWhiteSpace(receipt.CashRegisterNo))
        {
            issues.Add("EmptyCashRegisterNo");
        }

        if (string.IsNullOrWhiteSpace(receipt.CashierCode))
        {
            issues.Add("MissingCashier");
        }

        if (receipt.SaleRowCount > 1)
        {
            issues.Add("DuplicateSaleRow");
        }

        if (itemTotals.LineCount == 0 && receipt.SaleTotal != 0d)
        {
            issues.Add("MissingSaleItems");
        }

        if (paymentTotals.LineCount == 0 && receipt.SaleTotal != 0d)
        {
            issues.Add("MissingPayment");
        }

        if (paymentTotals.LineCount > 0 && !AmountsMatch(receipt.SaleTotal, paymentTotals.TotalAmount))
        {
            issues.Add(salePaymentDifference > 0 ? "MissingPaymentAmount" : "OverPaymentAmount");
        }

        if (itemTotals.LineCount > 0 && saleLineDifference != 0d)
        {
            issues.Add("SaleLineTotalMismatch");
        }

        return issues;
    }

    private static PaymentTotals SumPayments(
        IReadOnlyDictionary<string, PaymentTotals> paymentTotalsBySaleUuid,
        IReadOnlyCollection<string> saleUuids)
    {
        var rows = saleUuids.Select(uuid => paymentTotalsBySaleUuid.GetValueOrDefault(uuid, PaymentTotals.Empty)).ToArray();
        return new PaymentTotals(
            rows.Sum(item => item.LineCount),
            Round(rows.Sum(item => item.TotalAmount)),
            Round(rows.Sum(item => item.CashTotal)),
            Round(rows.Sum(item => item.CreditCardTotal)),
            Round(rows.Sum(item => item.GiftCardTotal)),
            Round(rows.Sum(item => item.OtherTotal)),
            Round(rows.Sum(item => item.UnknownTotal)),
            Round(rows.Sum(item => item.NoneTotal)),
            Round(rows.Sum(item => item.OnlineTotal)),
            Round(rows.Sum(item => item.StoreCardTotal)));
    }

    private static ItemTotals SumItems(
        IReadOnlyDictionary<string, ItemTotals> itemTotalsBySaleUuid,
        IReadOnlyCollection<string> saleUuids)
    {
        if (saleUuids.Count == 0)
        {
            return ItemTotals.Empty;
        }

        return new ItemTotals(
            saleUuids.Sum(uuid => itemTotalsBySaleUuid.TryGetValue(uuid, out var totals) ? totals.LineCount : 0),
            saleUuids.Sum(uuid => itemTotalsBySaleUuid.TryGetValue(uuid, out var totals) ? totals.Quantity : 0d),
            Round(saleUuids.Sum(uuid => itemTotalsBySaleUuid.TryGetValue(uuid, out var totals) ? totals.TotalAmount : 0d)));
    }

    private static PaymentTotals ToPaymentTotals(IEnumerable<PaymentRow> payments, bool includeSummary)
    {
        // Eşit tutarlı iki ödeme de geçerli olabilir. Fiş toplamını tutturmak için satır eleme.
        var rows = payments.ToArray();
        Span<decimal> totals = stackalloc decimal[PaymentCategoryCount];
        totals.Clear();
        decimal collected = 0;
        var unknown = false;
        foreach (var row in rows)
        {
            var category = row.Category;
            totals[(int)category] += (decimal)row.Amount;
            if (category != PaymentCategory.None)
            {
                collected += (decimal)row.Amount;
            }
            unknown |= !row.IsKnown;
        }

        static double Amount(decimal amount) => (double)Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var summary = string.Empty;
        var methodCount = 0;
        if (includeSummary || unknown)
        {
            var methods = rows.GroupBy(row => (row.MethodId, row.PaymentMethodCode))
                .OrderBy(group => group.Min(row => row.Id))
                .ToArray();
            methodCount = methods.Length;
            var culture = CultureInfo.GetCultureInfo("tr-TR");
            summary = string.Join(" · ", methods.Select(group =>
                $"{group.First().Name} {Round(group.Sum(item => item.Amount)).ToString("N2", culture)} TL"));
        }

        return new PaymentTotals(
            rows.Length,
            Amount(collected),
            Amount(totals[(int)PaymentCategory.Cash]),
            Amount(totals[(int)PaymentCategory.CreditCard]),
            Amount(totals[(int)PaymentCategory.GiftCard]),
            Amount(totals[(int)PaymentCategory.Other]),
            Amount(totals[(int)PaymentCategory.Unknown]),
            Amount(totals[(int)PaymentCategory.None]),
            Amount(totals[(int)PaymentCategory.Online]),
            Amount(totals[(int)PaymentCategory.StoreCard]),
            unknown,
            summary,
            methodCount);
    }

    private static PaymentCategory ClassifyPaymentMethod(
        PaymentMethodInfo? paymentMethod,
        string paymentMethodCode)
    {
        if (paymentMethod is null)
        {
            return string.IsNullOrWhiteSpace(paymentMethodCode)
                ? PaymentCategory.Unknown
                : ClassifyPaymentMethodByName(paymentMethodCode, PaymentCategory.Unknown);
        }

        return paymentMethod.PavoType switch
        {
            1 => PaymentCategory.Cash,
            2 => PaymentCategory.CreditCard,
            3 or 13 => PaymentCategory.GiftCard,
            22 => PaymentCategory.Online,
            0 when NormalizeToken(paymentMethod.Name).Contains("furpa") => PaymentCategory.StoreCard,
            14 when NormalizeToken(paymentMethod.Name).Contains("odemesiz", StringComparison.OrdinalIgnoreCase) => PaymentCategory.None,
            _ => ClassifyPaymentMethodByName(paymentMethod.Name, PaymentCategory.Other)
        };
    }

    private static PaymentCategory ClassifyPaymentMethodByName(
        string paymentMethodName,
        PaymentCategory fallback)
    {
        var normalized = NormalizeToken(paymentMethodName);

        if (string.IsNullOrWhiteSpace(normalized))
        {
            return fallback;
        }

        if (normalized.Contains("odemesiz", StringComparison.OrdinalIgnoreCase))
        {
            return PaymentCategory.None;
        }

        if (normalized.Contains("nakit", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("cash", StringComparison.OrdinalIgnoreCase))
        {
            return PaymentCategory.Cash;
        }

        if (normalized.Contains("multinet", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("ticket", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("metropol", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("setcard", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("pluxee", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("sodexo", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("gift", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("yemek", StringComparison.OrdinalIgnoreCase))
        {
            return PaymentCategory.GiftCard;
        }

        if (normalized.Contains("kredi", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("credit", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("kart", StringComparison.OrdinalIgnoreCase))
        {
            return PaymentCategory.CreditCard;
        }

        return fallback;
    }

    private static string ResolveIssueDescription(string issue, YeniKasaFisMutabakatItemDto item) =>
        issue switch
        {
            "UnknownPaymentMethod" => $"Ödeme yöntemi eşleştirilemedi. {item.PaymentSummary}",
            "DuplicateReceiptNumber" => "Aynı gün ve kasada bu numarayla birden fazla fiş var.",
            "MissingUuid" => "Fis uuid alani bos.",
            "MissingWarehouseMapping" => "Sube kodu Mikro/Shopigo depo eslesmesine donusturulemedi.",
            "EmptyCashRegisterNo" => "Kasa no bos geldi.",
            "MissingCashier" => "Kasiyer kodu bos geldi.",
            "DuplicateSaleRow" => "Ayni satis anahtari birden fazla satirda geldi.",
            "MissingSaleItems" => "Satis toplamı var fakat urun satiri bulunamadi.",
            "MissingPayment" => "Satis toplamı var fakat odeme satiri bulunamadi.",
            "MissingPaymentAmount" => "Fis toplami odeme toplamindan buyuk.",
            "OverPaymentAmount" => "Odeme toplami fis toplamindan buyuk.",
            "SaleLineTotalMismatch" => "Fis toplami ile urun satirlari toplami uyusmuyor.",
            _ => $"{item.ReceiptNumber} fisinde {issue} anomalisi bulundu."
        };

    private static string ResolveSeverity(string issue) =>
        issue switch
        {
            "MissingPayment" or "MissingPaymentAmount" or "OverPaymentAmount" or "SaleLineTotalMismatch" => "High",
            "DuplicateSaleRow" or "MissingSaleItems" or "DuplicateReceiptNumber" or "UnknownPaymentMethod" => "Medium",
            _ => "Low"
        };

    private static int SeverityRank(string severity) =>
        severity switch
        {
            "High" => 0,
            "Medium" => 1,
            _ => 2
        };

    private static string ResolveRiskLevel(
        int problemReceiptCount,
        int criticalProblemCount,
        double differenceTotal)
    {
        if (criticalProblemCount > 0 || !AmountsMatch(differenceTotal, 0d))
        {
            return "Critical";
        }

        return problemReceiptCount > 0 ? "Warning" : "Healthy";
    }

    private static int RiskRank(string riskLevel) =>
        riskLevel switch
        {
            "Critical" => 3,
            "Warning" => 2,
            _ => 1
        };

    private static YeniKasaAnalizRequest NormalizeRequest(YeniKasaAnalizRequest request)
    {
        if (request.StartDate == default)
        {
            throw new ArgumentException("Start date is required.", nameof(request.StartDate));
        }

        if (request.EndDate == default)
        {
            throw new ArgumentException("End date is required.", nameof(request.EndDate));
        }

        if (request.WarehouseNo is <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;

        if (endDate == DateTime.MaxValue.Date)
        {
            throw new ArgumentException("Geçersiz bitiş tarihi.", nameof(request.EndDate));
        }

        if (endDate < startDate)
        {
            throw new ArgumentException("End date can not be earlier than start date.", nameof(request.EndDate));
        }

        return request with
        {
            StartDate = startDate,
            EndDate = endDate,
            CashRegisterNo = NormalizeCode(request.CashRegisterNo),
            CashierCode = NormalizeCode(request.CashierCode),
            Take = Math.Clamp(request.Take <= 0 ? 500 : request.Take, 1, MaxTake)
        };
    }

    private static YeniKasaFisDetayRequest NormalizeFisDetayRequest(YeniKasaFisDetayRequest request)
    {
        var uuid = NormalizeCode(request.Uuid);

        if (!string.IsNullOrWhiteSpace(uuid))
        {
            return request with
            {
                Uuid = uuid,
                CashRegisterNo = NormalizeCode(request.CashRegisterNo),
                ReceiptNumber = NormalizeCode(request.ReceiptNumber)
            };
        }

        if (!request.BusinessDate.HasValue || request.BusinessDate.Value.Date == DateTime.MaxValue.Date)
        {
            throw new ArgumentException("Business date is required when uuid is empty.", nameof(request.BusinessDate));
        }

        if (request.WarehouseNo is null or <= 0)
        {
            throw new ArgumentException("Warehouse no is required when uuid is empty.", nameof(request.WarehouseNo));
        }

        if (string.IsNullOrWhiteSpace(request.CashRegisterNo))
        {
            throw new ArgumentException("Cash register no is required when uuid is empty.", nameof(request.CashRegisterNo));
        }

        if (string.IsNullOrWhiteSpace(request.ReceiptNumber))
        {
            throw new ArgumentException("Receipt number is required when uuid is empty.", nameof(request.ReceiptNumber));
        }

        return request with
        {
            Uuid = string.Empty,
            BusinessDate = request.BusinessDate.Value.Date,
            CashRegisterNo = NormalizeCode(request.CashRegisterNo),
            ReceiptNumber = NormalizeCode(request.ReceiptNumber)
        };
    }

    private static string ResolveSaleKey(SaleRow sale)
    {
        if (!string.IsNullOrWhiteSpace(sale.Uuid))
        {
            return $"uuid:{NormalizeCode(sale.Uuid)}";
        }

        if (!string.IsNullOrWhiteSpace(sale.ReceiptNumber))
        {
            return $"receipt:{sale.BusinessDate:yyyyMMdd}:{NormalizeCode(sale.WarehouseCode)}:{NormalizeCode(sale.CashRegisterNo)}:{NormalizeCode(sale.ReceiptNumber)}";
        }

        return $"id:{sale.Id.ToString(CultureInfo.InvariantCulture)}";
    }

    private static bool AmountsMatch(double left, double right) =>
        Round(left) == Round(right);

    private static int ParseInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;

    private static string NormalizeCode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    private static string FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;

    private static double Round(double value) =>
        (double)Math.Round((decimal)value, 2, MidpointRounding.AwayFromZero);

    private static string NormalizeToken(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : new string(value
                .Trim()
                .Where(character => !char.IsWhiteSpace(character) && character != '-' && character != '_')
                .ToArray())
            .ToLowerInvariant().Replace('ö', 'o');

    private sealed record AnalysisData(
        IReadOnlyCollection<SaleRow> Sales,
        IReadOnlyCollection<ReceiptRow> Receipts,
        IReadOnlyCollection<SaleItemRow> SaleItems,
        IReadOnlyCollection<PaymentRow> Payments,
        IReadOnlyDictionary<string, ItemTotals> ItemTotalsBySaleUuid,
        IReadOnlyDictionary<string, PaymentTotals> PaymentTotalsBySaleUuid,
        IReadOnlyDictionary<int, string> BranchNames,
        IReadOnlyDictionary<string, string> EmployeeNames);

    private sealed record SaleRow(
        int Id,
        string Uuid,
        string ReceiptNumber,
        string WarehouseCode,
        string CashRegisterNo,
        string CashierCode,
        DateTime ReceivedAt,
        double SaleTotal,
        int? PromotionId,
        double? OriginalPrice,
        double Discount,
        double RemainingAmount,
        string MarketId,
        string Status,
        string? DocumentNo,
        string? InvoiceNo,
        string? DeviceSerialNo)
    {
        public DateTime BusinessDate => ReceivedAt.Date;

        public int WarehouseNo => ParseInt(WarehouseCode);
    }

    private sealed record ReceiptRow(
        DateTime BusinessDate,
        int WarehouseNo,
        string WarehouseCode,
        string CashRegisterNo,
        string CashierCode,
        string SaleKey,
        string Uuid,
        string ReceiptNumber,
        int SaleRowCount,
        double SaleTotal,
        int? PromotionId,
        double? OriginalPrice,
        double Discount,
        DateTime FirstReceivedAt,
        DateTime LastReceivedAt);

    private sealed record SaleItemRow(
        int Id,
        string SaleUuid,
        decimal Quantity,
        double TotalPrice,
        int LineCount,
        string? InventoryCode,
        string? InventoryName,
        string? Barcode,
        double? UnitPrice);

    private sealed record PaymentRow(
        int Id,
        string SaleUuid,
        string PaymentMethodCode,
        double Amount,
        int? PaymentMethodId,
        bool IsCheckVoucher = false)
    {
        public PaymentMethodInfo? Method { get; set; }
        public PaymentCategory Category => IsCheckVoucher ? PaymentCategory.GiftCard : ClassifyPaymentMethod(Method, PaymentMethodCode);
        public string Name => IsCheckVoucher ? CheckVoucherMethodName : FirstNonEmpty(Method?.Name, $"Tanımsız ({PaymentMethodCode})");
        public int? MethodId => Method?.Id ?? PaymentMethodId;
        public bool IsKnown => IsCheckVoucher || Method is not null;
    }

    private sealed record ItemTotals(
        int LineCount,
        double Quantity,
        double TotalAmount)
    {
        public static ItemTotals Empty { get; } = new(0, 0d, 0d);
    }

    private sealed record PaymentTotals(
        int LineCount,
        double TotalAmount,
        double CashTotal,
        double CreditCardTotal,
        double GiftCardTotal,
        double OtherTotal,
        double UnknownTotal,
        double NoneTotal,
        double OnlineTotal = 0,
        double StoreCardTotal = 0,
        bool HasUnknownMethod = false,
        string Summary = "",
        int MethodCount = 0)
    {
        public static PaymentTotals Empty { get; } = new(0, 0d, 0d, 0d, 0d, 0d, 0d, 0d);
    }

    private sealed record PaymentMethodInfo(
        int Id,
        string Name,
        int PavoType,
        int PavoMediator);

    private static readonly int PaymentCategoryCount = Enum.GetValues<PaymentCategory>().Length;

    private enum PaymentCategory
    {
        None,
        Cash,
        CreditCard,
        GiftCard,
        Online,
        StoreCard,
        Other,
        Unknown
    }
}
