using System.Data;
using System.Globalization;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaHareketAktarimi;
using FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

public sealed partial class MuhasebeIzlemeMerkeziService(
    ShopigoCiroDbContext shopigoDbContext,
    IKasaHareketAktarimiService kasaHareketAktarimiService,
    IConfiguration configuration,
    ILogger<MuhasebeIzlemeMerkeziService> logger)
    : IMuhasebeIzlemeMerkeziService
{
    private const decimal AmountTolerance = 0.01m;
    private static readonly TimeSpan PavoExpectedAt = new(0, 35, 0);
    private static readonly TimeSpan LegacyPosExpectedAt = new(5, 25, 0);

    public async Task<MuhasebeGunlukKokpitDto> GetGunlukKokpitAsync(
        MuhasebeIzlemeRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date);

        var pavoTask = CaptureAsync(
            "Pavo/Shopigo",
            () => GetPosMikroMutabakatAsync(
                new PosMikroMutabakatRequest(request.Date, request.WarehouseNo, null, null, 0),
                cancellationToken));
        var legacyTask = CaptureAsync(
            "Eski POS",
            () => kasaHareketAktarimiService.GetSalesComparisonAsync(
                new KasaHareketSalesComparisonRequest(request.Date, request.WarehouseNo),
                cancellationToken));
        var zReportTask = CaptureAsync(
            "Z raporu",
            () => GetZRaporYevmiyeMutabakatAsync(request, cancellationToken));

        await Task.WhenAll(pavoTask, legacyTask, zReportTask);

        var pavoResult = await pavoTask;
        var legacyResult = await legacyTask;
        var zReportResult = await zReportTask;
        var warnings = new[] { pavoResult.Error, legacyResult.Error, zReportResult.Error }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();

        var pavoByWarehouse = pavoResult.Value?.Items
            .GroupBy(item => item.WarehouseNo)
            .ToDictionary(group => group.Key, BuildPavoStage);
        var legacyByWarehouse = legacyResult.Value?.Rows
            .ToDictionary(item => item.BranchNo, item => BuildLegacyStage(item, request.Date));
        var zReportByWarehouse = zReportResult.Value?.Items
            .GroupBy(item => item.WarehouseNo)
            .ToDictionary(group => group.Key, BuildZReportStage);

        var warehouseNos = (pavoByWarehouse?.Keys ?? Enumerable.Empty<int>())
            .Concat(legacyByWarehouse?.Keys ?? Enumerable.Empty<int>())
            .Concat(zReportByWarehouse?.Keys ?? Enumerable.Empty<int>())
            .Distinct()
            .Where(warehouseNo => !request.WarehouseNo.HasValue || warehouseNo == request.WarehouseNo.Value)
            .OrderBy(warehouseNo => warehouseNo)
            .ToArray();

        var rows = warehouseNos.Select(warehouseNo =>
        {
            var pavo = ResolvePavoStage(pavoByWarehouse, warehouseNo, pavoResult.Error, request.Date);
            var legacy = ResolveLegacyStage(legacyByWarehouse, warehouseNo, legacyResult.Error, request.Date);
            var zReport = ResolveZReportStage(zReportByWarehouse, warehouseNo, zReportResult.Error);
            var issues = CollectIssues(
                pavoResult.Value?.Items.Where(item => item.WarehouseNo == warehouseNo).SelectMany(item => item.Issues),
                zReportResult.Value?.Items.Where(item => item.WarehouseNo == warehouseNo).SelectMany(item => item.Issues),
                legacy.SourceDataWarning
                    ? new[] { "Eski POS kaynak fis baslik/satir tutarliligi kontrol edilmeli." }
                    : null);

            return new MuhasebeGunlukKokpitRowDto(
                warehouseNo,
                ResolveWarehouseName(warehouseNo, pavoResult.Value, legacyResult.Value, zReportResult.Value),
                WorstStatus(pavo.Status, legacy.Status, zReport.Status),
                issues,
                pavo,
                legacy,
                zReport);
        }).ToArray();

        return new MuhasebeGunlukKokpitDto(
            request.Date.Date,
            DateTime.UtcNow,
            "Live",
            warnings,
            new MuhasebeGunlukKokpitSummaryDto(
                rows.Length,
                rows.Count(row => row.OverallStatus == MonitoringStatus.Completed),
                rows.Count(row => row.OverallStatus == MonitoringStatus.Waiting),
                rows.Count(row => row.OverallStatus == MonitoringStatus.Warning),
                rows.Count(row => row.OverallStatus is MonitoringStatus.Critical or MonitoringStatus.SourceUnavailable),
                pavoResult.Value?.Summary.MissingCurrentCount ?? 0,
                pavoResult.Value?.Summary.MissingStockCount ?? 0,
                pavoResult.Value?.Summary.FalseTransferredCount ?? 0,
                pavoResult.Value?.Summary.ReceiptCollisionCount ?? 0,
                zReportResult.Value?.Summary.SentWithoutJournalCount ?? 0),
            rows);
    }

    public async Task<PosMikroMutabakatDto> GetPosMikroMutabakatAsync(
        PosMikroMutabakatRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date);
        if (request.Take < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request.Take), "Take sifirdan kucuk olamaz.");
        }

        var date = request.Date.Date;
        var nextDate = date.AddDays(1);
        var salesScope = shopigoDbContext.ReceivedSales
            .AsNoTracking()
            .Where(item => item.DeletedAt == null
                           && item.Status == "4"
                           && item.IsRefund != true
                           && (item.CreatedAt ?? item.ReceivedAt) >= date
                           && (item.CreatedAt ?? item.ReceivedAt) < nextDate);
        var sales = await salesScope
            .Select(item => new PavoSaleSourceRow(
                item.Id,
                item.Uuid ?? string.Empty,
                item.MarketId ?? string.Empty,
                item.Subeno ?? string.Empty,
                item.Kasano ?? string.Empty,
                item.ReceiptNumber ?? string.Empty,
                item.InvoiceNo ?? string.Empty,
                item.CihazSeriNo ?? string.Empty,
                item.TotalPrice ?? 0d,
                item.MikroyaAktarildi == 1 || item.Transferred == 1 || item.SyncTransferred == 1,
                item.Customer ?? string.Empty,
                item.CreatedAt,
                item.ReceivedAt))
            .ToArrayAsync(cancellationToken);

        var openAccountMediatorCodes = (await shopigoDbContext.PaymentMethods
                .AsNoTracking()
                .Where(item => item.PavoType == 22 && item.PavoMediator == 14)
                .Select(item => item.PavoMediator)
                .Distinct()
                .ToArrayAsync(cancellationToken))
            .Select(item => item.ToString(CultureInfo.InvariantCulture))
            .ToArray();
        var openAccountSaleUuids = openAccountMediatorCodes.Length == 0 || sales.Length == 0
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : (await (from sale in salesScope
                      join payment in shopigoDbContext.Payments.AsNoTracking()
                          on sale.Uuid equals payment.SaleUuid
                      where payment.DeletedAt == null
                            && payment.PaymentMethod != null
                            && openAccountMediatorCodes.Contains(payment.PaymentMethod)
                      select sale.Uuid!)
                    .Distinct()
                    .ToArrayAsync(cancellationToken))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var saleLineCounts = sales.Length == 0
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : (await (from sale in salesScope
                      join line in shopigoDbContext.SaleItems.AsNoTracking()
                          on sale.Uuid equals line.SaleUuid
                      where line.DeletedAt == null
                      select line)
                    .GroupBy(line => line.SaleUuid!)
                    .Select(group => new { Uuid = group.Key, Count = group.Count() })
                    .ToArrayAsync(cancellationToken))
                .ToDictionary(item => item.Uuid, item => item.Count, StringComparer.OrdinalIgnoreCase);

        var refundScope = shopigoDbContext.SaleRefunds
            .AsNoTracking()
            .Where(item => item.DeletedAt == null
                           && (item.CreatedAt ?? item.ReceivedAt) >= date
                           && (item.CreatedAt ?? item.ReceivedAt) < nextDate);
        var refunds = await refundScope
            .Select(item => new PavoRefundSourceRow(
                item.Uuid,
                item.SaleUuid ?? string.Empty,
                item.MarketId ?? string.Empty,
                item.ReceiptNumber ?? string.Empty,
                item.TotalRefundAmount ?? 0d,
                item.MikroyaAktarildi == 1,
                item.CreatedAt,
                item.ReceivedAt))
            .ToArrayAsync(cancellationToken);
        var refundLineCounts = refunds.Length == 0
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : (await (from refund in refundScope
                      join line in shopigoDbContext.SaleRefundItems.AsNoTracking()
                          on refund.Uuid equals line.RefundUuid
                      where line.DeletedAt == null
                      select line)
                    .GroupBy(line => line.RefundUuid!)
                    .Select(group => new { Uuid = group.Key, Count = group.Count() })
                    .ToArrayAsync(cancellationToken))
                .ToDictionary(item => item.Uuid, item => item.Count, StringComparer.OrdinalIgnoreCase);

        var normalizedSales = sales.Select(item =>
        {
            var uuid = item.Uuid.Trim();
            var sourceKind = ResolveSourceKind(item.Customer, openAccountSaleUuids.Contains(uuid));
            var warehouseNo = ResolveWarehouseNo(item.MarketId, item.WarehouseCode);
            return new PavoSourceRow(
                uuid.Length > 0 ? $"sale:{uuid}" : $"sale-id:{item.Id}",
                item.Id,
                uuid,
                sourceKind,
                string.Empty,
                warehouseNo,
                item.CashRegisterNo.Trim(),
                item.ReceiptNumber.Trim(),
                item.InvoiceNo.Trim(),
                item.DeviceSerialNo.Trim(),
                item.TotalPrice,
                item.MarkedTransferred,
                BuildExpectedSeries(sourceKind, warehouseNo),
                saleLineCounts.GetValueOrDefault(uuid),
                item.CreatedAt,
                item.ReceivedAt,
                HasWarehouseCodeConflict(item.MarketId, item.WarehouseCode));
        });
        var normalizedRefunds = refunds.Select((item, index) =>
        {
            var uuid = item.Uuid.Trim();
            var warehouseNo = ParseWarehouseNo(item.MarketId);
            return new PavoSourceRow(
                uuid.Length > 0 ? $"refund:{uuid}" : $"refund-row:{index}",
                0,
                uuid,
                PavoSourceKind.Refund,
                item.OriginalSaleUuid.Trim(),
                warehouseNo,
                string.Empty,
                item.ReceiptNumber.Trim(),
                string.Empty,
                string.Empty,
                item.TotalPrice,
                item.MarkedTransferred,
                BuildExpectedSeries(PavoSourceKind.Refund, warehouseNo),
                refundLineCounts.GetValueOrDefault(uuid),
                item.CreatedAt,
                item.ReceivedAt,
                false);
        });
        var normalized = normalizedSales
            .Concat(normalizedRefunds)
            .Where(item => item.WarehouseNo > 0
                           && (!request.WarehouseNo.HasValue || item.WarehouseNo == request.WarehouseNo.Value))
            .ToArray();

        var targets = await ReadPavoMikroTargetsAsync(date, normalized, cancellationToken);
        var targetBySourceKey = targets.ToDictionary(item => item.SourceKey, StringComparer.OrdinalIgnoreCase);
        var duplicateInvoiceNos = normalized
            .Where(item => item.InvoiceNo.Length > 0)
            .GroupBy(item => item.InvoiceNo, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var receiptCollisions = normalized
            .Where(item => item.ReceiptNumber.Length > 0)
            .GroupBy(item => (item.WarehouseNo, ReceiptNo: item.ReceiptNumber.ToUpperInvariant()))
            .Where(group => group.Select(item => item.CashRegisterNo).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(group => group.Key)
            .ToHashSet();
        var warehouseNames = await ReadWarehouseNamesAsync(normalized.Select(item => item.WarehouseNo), cancellationToken);

        var allItems = normalized.Select(source =>
        {
            targetBySourceKey.TryGetValue(source.SourceKey, out var target);
            target ??= new PavoTargetRow(source.SourceKey, 0, 0m, 0, string.Empty, 0);
            var sourceAmount = Convert.ToDecimal(source.TotalPrice, CultureInfo.InvariantCulture)
                               * (source.SourceKind == PavoSourceKind.Refund ? -1m : 1m);
            var matchMethod = target.UuidDocumentCount > 0
                ? PavoMatchMethod.Uuid
                : target.InvoiceCandidateCount > 0
                    ? PavoMatchMethod.InvoiceCandidate
                    : PavoMatchMethod.None;
            var hasStockMovement = target.StockMovementCount > 0;
            var hasLineCountMismatch = source.SourceLineCount > 0
                                       && target.StockMovementCount != source.SourceLineCount;
            var hasSeriesMismatch = target.ActualSeries.Length > 0
                                    && !target.ActualSeries.Equals(source.ExpectedSeries, StringComparison.OrdinalIgnoreCase);
            var issues = new List<string>();
            if (source.Uuid.Length == 0)
            {
                issues.Add("Kaynak UUID bos; guvenli Mikro eslestirmesi yapilamaz.");
            }
            if (source.SourceLineCount == 0)
            {
                issues.Add("Kaynak fisin aktif urun satiri bulunamadi.");
            }
            if (source.SourceKind != PavoSourceKind.Refund && source.InvoiceNo.Length == 0)
            {
                issues.Add("Pavo fisinde e-belge/fatura numarasi yok.");
            }
            if (duplicateInvoiceNos.Contains(source.InvoiceNo))
            {
                issues.Add("Ayni e-belge/fatura numarasi birden fazla Pavo fisinde kullanilmis.");
            }
            if (receiptCollisions.Contains((source.WarehouseNo, source.ReceiptNumber.ToUpperInvariant())))
            {
                issues.Add("Ayni fis numarasi ayni subede birden fazla kasada kullanilmis.");
            }
            if (source.WarehouseCodeConflict)
            {
                issues.Add("Shopigo market_id ile subeno farkli; hedef sube market_id onceligiyle belirlendi.");
            }
            if (source.CreatedAt.HasValue && source.ReceivedAt.HasValue
                && source.CreatedAt.Value.Date != source.ReceivedAt.Value.Date)
            {
                issues.Add("Satis tarihi ile sisteme alinma tarihi farkli gunlerde.");
            }
            if (target.UuidDocumentCount == 0)
            {
                issues.Add(target.InvoiceCandidateCount > 0
                    ? "Mikro'da belge numarasiyla aday evrak var ancak Shopigo UUID eslesmiyor."
                    : "Mikro'da Shopigo UUID ile eslesen cari hareketi bulunamadi.");
            }
            if (target.UuidDocumentCount > 1)
            {
                issues.Add("Ayni Shopigo UUID birden fazla Mikro cari hareketinde kullanilmis.");
            }
            if (hasSeriesMismatch)
            {
                issues.Add($"Mikro evrak serisi beklenen {source.ExpectedSeries} yerine {target.ActualSeries}.");
            }
            if (target.UuidDocumentCount > 0 && !hasStockMovement)
            {
                issues.Add("UUID ile cari hareket bulundu ancak bagli Mikro stok hareketi yok.");
            }
            if (target.UuidDocumentCount > 0 && hasLineCountMismatch)
            {
                issues.Add($"Kaynakta {source.SourceLineCount}, Mikro'da {target.StockMovementCount} stok satiri var.");
            }
            if (target.UuidDocumentCount == 1 && Math.Abs(sourceAmount - target.CurrentAmount) > AmountTolerance)
            {
                issues.Add($"Pavo ile Mikro cari tutari arasinda {Math.Abs(sourceAmount - target.CurrentAmount):N2} TL fark var.");
            }
            if (source.MarkedTransferred && (target.UuidDocumentCount != 1 || !hasStockMovement || hasLineCountMismatch))
            {
                issues.Add("Kaynak aktarildi diyor ancak Mikro kaniti eksik veya kismi.");
            }
            if (!source.MarkedTransferred && target.UuidDocumentCount == 1 && hasStockMovement && !hasLineCountMismatch)
            {
                issues.Add("Mikro evraki dogrulandi ancak Shopigo aktarim isareti guncel degil.");
            }

            return new PosMikroMutabakatItemDto(
                source.Id,
                date,
                source.WarehouseNo,
                warehouseNames.GetValueOrDefault(source.WarehouseNo, $"Depo {source.WarehouseNo}"),
                source.CashRegisterNo,
                source.DeviceSerialNo,
                source.ReceiptNumber,
                source.InvoiceNo,
                source.Uuid,
                sourceAmount,
                source.MarkedTransferred,
                target.UuidDocumentCount,
                target.CurrentAmount,
                hasStockMovement,
                ResolvePavoItemStatus(source, target, duplicateInvoiceNos, receiptCollisions, sourceAmount),
                issues,
                source.ReceivedAt,
                source.SourceKey,
                source.SourceKind,
                source.OriginalSaleUuid,
                source.ExpectedSeries,
                target.ActualSeries,
                matchMethod,
                source.SourceLineCount,
                target.StockMovementCount,
                source.CreatedAt,
                source.WarehouseCodeConflict);
        }).OrderBy(item => item.WarehouseNo).ThenBy(item => item.CashRegisterNo).ThenBy(item => item.ReceiptNumber).ToArray();

        var filtered = ApplyPavoFilters(allItems, request.Status, request.Search);
        if (request.Take > 0)
        {
            filtered = filtered.Take(request.Take).ToArray();
        }

        return new PosMikroMutabakatDto(
            date,
            DateTime.UtcNow,
            request.WarehouseNo,
            new PosMikroMutabakatSummaryDto(
                allItems.Length,
                allItems.Sum(item => item.SourceAmount),
                allItems.Count(item => item.Status == MonitoringStatus.Completed),
                allItems.Count(item => item.MikroCurrentDocumentCount == 0),
                allItems.Count(item => !item.HasMikroStockMovement),
                allItems.Count(item => item.SourceMarkedTransferred
                                       && (item.MikroCurrentDocumentCount != 1
                                           || !item.HasMikroStockMovement
                                           || item.SourceLineCount != item.MikroStockMovementCount)),
                allItems.Count(item => item.SourceKind != PavoSourceKind.Refund && string.IsNullOrWhiteSpace(item.InvoiceNo)),
                allItems.Count(item => item.Issues.Any(issue => issue.Contains("birden fazla Pavo", StringComparison.Ordinal))),
                allItems.Count(item => item.Issues.Any(issue => issue.Contains("birden fazla kasada", StringComparison.Ordinal))),
                allItems.Count(item => item.SourceKind == PavoSourceKind.Sale),
                allItems.Count(item => item.SourceKind == PavoSourceKind.OpenAccount),
                allItems.Count(item => item.SourceKind == PavoSourceKind.Refund),
                allItems.Count(item => item.MatchMethod == PavoMatchMethod.Uuid),
                allItems.Count(item => item.MatchMethod == PavoMatchMethod.InvoiceCandidate),
                allItems.Count(item => !item.SourceMarkedTransferred
                                       && item.MikroCurrentDocumentCount == 1
                                       && item.HasMikroStockMovement
                                       && item.SourceLineCount == item.MikroStockMovementCount),
                allItems.Count(item => item.MikroCurrentDocumentCount > 0
                                       && item.SourceLineCount != item.MikroStockMovementCount),
                allItems.Count(item => item.ActualSeries.Length > 0
                                       && !item.ActualSeries.Equals(item.ExpectedSeries, StringComparison.OrdinalIgnoreCase))),
            filtered);
    }

    public async Task<ZRaporYevmiyeMutabakatDto> GetZRaporYevmiyeMutabakatAsync(
        MuhasebeIzlemeRequest request,
        CancellationToken cancellationToken)
    {
        ValidateDate(request.Date);
        var rows = await ReadZReportRowsAsync(request.Date.Date, request.WarehouseNo, cancellationToken);
        var items = rows.Select(row =>
        {
            var issues = new List<string>();
            var status = ResolveZReportStatus(row, request.Date.Date, issues);
            return new ZRaporYevmiyeMutabakatItemDto(
                row.TotalId,
                request.Date.Date,
                row.WarehouseNo,
                row.WarehouseName,
                row.CashRegisterNo,
                row.ZNo,
                row.BillNo,
                row.ReportAmount,
                row.IsSent,
                row.JournalDocumentCount,
                row.JournalDebitTotal,
                row.JournalCreditTotal,
                status,
                issues);
        }).OrderBy(item => item.WarehouseNo).ThenBy(item => item.CashRegisterNo).ThenBy(item => item.ZNo).ToArray();

        return new ZRaporYevmiyeMutabakatDto(
            request.Date.Date,
            DateTime.UtcNow,
            request.WarehouseNo,
            new ZRaporYevmiyeMutabakatSummaryDto(
                items.Length,
                items.Sum(item => item.ReportAmount),
                items.Count(item => item.Status == MonitoringStatus.Waiting),
                items.Count(item => item.Status == MonitoringStatus.Warning),
                items.Count(item => item.Status == MonitoringStatus.Critical),
                items.Count(item => item.IsSent && item.JournalDocumentCount == 0),
                items.Count(item => item.JournalDocumentCount > 1)),
            items);
    }

    private async Task<CapturedResult<T>> CaptureAsync<T>(string sourceName, Func<Task<T>> operation)
    {
        try
        {
            return new CapturedResult<T>(await operation(), null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Muhasebe izleme kaynagi okunamadi. Source={Source}", sourceName);
            return new CapturedResult<T>(default, $"{sourceName} kaynagi su anda okunamadi. Ayrinti icin uygulama logunu kontrol edin.");
        }
    }

    private async Task<IReadOnlyCollection<PavoTargetRow>> ReadPavoMikroTargetsAsync(
        DateTime date,
        IReadOnlyCollection<PavoSourceRow> sources,
        CancellationToken cancellationToken)
    {
        var expected = sources
            .Select(item => new
            {
                item.SourceKey,
                SourceUuid = item.Uuid,
                item.ExpectedSeries,
                item.InvoiceNo
            })
            .ToArray();
        if (expected.Length == 0)
        {
            return [];
        }

        const string sql = """
            DECLARE @Expected TABLE
            (
                SourceKey nvarchar(180) NOT NULL PRIMARY KEY,
                SourceUuid nvarchar(100) NOT NULL,
                ExpectedSeries nvarchar(20) NOT NULL,
                InvoiceNo nvarchar(50) NOT NULL
            );

            INSERT INTO @Expected (SourceKey, SourceUuid, ExpectedSeries, InvoiceNo)
            SELECT SourceKey, SourceUuid, ExpectedSeries, InvoiceNo
            FROM OPENJSON(@expectedJson)
            WITH
            (
                SourceKey nvarchar(180) '$.SourceKey',
                SourceUuid nvarchar(100) '$.SourceUuid',
                ExpectedSeries nvarchar(20) '$.ExpectedSeries',
                InvoiceNo nvarchar(50) '$.InvoiceNo'
            );

            WITH UuidDocuments AS
            (
                SELECT
                    expected.SourceKey,
                    movement.cha_Guid,
                    movement.cha_evrakno_seri,
                    movement.cha_meblag,
                    movement.cha_tip
                FROM @Expected AS expected
                INNER JOIN dbo.CARI_HESAP_HAREKETLERI AS movement WITH (READUNCOMMITTED)
                    ON NULLIF(expected.SourceUuid, N'') IS NOT NULL
                   AND movement.cha_diger_belge_adi = expected.SourceUuid
                   AND movement.cha_tarihi >= @date
                   AND movement.cha_tarihi < @nextDate
            ),
            UuidDocumentTotals AS
            (
                SELECT
                    document.SourceKey,
                    COUNT(DISTINCT document.cha_Guid) AS UuidDocumentCount,
                    SUM(CASE WHEN document.cha_tip = 1
                             THEN -ABS(ISNULL(document.cha_meblag, 0))
                             ELSE ISNULL(document.cha_meblag, 0) END) AS CurrentAmount,
                    MAX(document.cha_evrakno_seri) AS ActualSeries
                FROM UuidDocuments AS document
                GROUP BY document.SourceKey
            ),
            StockEvidence AS
            (
                SELECT
                    document.SourceKey,
                    COUNT(DISTINCT movement.sth_Guid) AS StockMovementCount
                FROM UuidDocuments AS document
                INNER JOIN dbo.STOK_HAREKETLERI AS movement WITH (READUNCOMMITTED)
                    ON movement.sth_fat_uid = document.cha_Guid
                GROUP BY document.SourceKey
            ),
            InvoiceCandidates AS
            (
                SELECT
                    expected.SourceKey,
                    COUNT(DISTINCT movement.cha_Guid) AS InvoiceCandidateCount
                FROM @Expected AS expected
                INNER JOIN dbo.CARI_HESAP_HAREKETLERI AS movement WITH (READUNCOMMITTED)
                    ON NULLIF(expected.InvoiceNo, N'') IS NOT NULL
                   AND movement.cha_belge_no = expected.InvoiceNo
                   AND movement.cha_evrakno_seri = expected.ExpectedSeries
                   AND movement.cha_tarihi >= @date
                   AND movement.cha_tarihi < @nextDate
                GROUP BY expected.SourceKey
            )
            SELECT
                expected.SourceKey,
                ISNULL(document.UuidDocumentCount, 0) AS UuidDocumentCount,
                ISNULL(document.CurrentAmount, 0) AS CurrentAmount,
                ISNULL(stock.StockMovementCount, 0) AS StockMovementCount,
                ISNULL(document.ActualSeries, N'') AS ActualSeries,
                ISNULL(candidate.InvoiceCandidateCount, 0) AS InvoiceCandidateCount
            FROM @Expected AS expected
            LEFT JOIN UuidDocumentTotals AS document ON document.SourceKey = expected.SourceKey
            LEFT JOIN StockEvidence AS stock ON stock.SourceKey = expected.SourceKey
            LEFT JOIN InvoiceCandidates AS candidate ON candidate.SourceKey = expected.SourceKey;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.Add("@expectedJson", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(expected);
        command.Parameters.Add("@date", SqlDbType.Date).Value = date;
        command.Parameters.Add("@nextDate", SqlDbType.Date).Value = date.AddDays(1);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<PavoTargetRow>(expected.Length);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new PavoTargetRow(
                reader.GetString(0),
                reader.GetInt32(1),
                Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.GetInt32(5)));
        }
        return rows;
    }

    private async Task<Dictionary<int, string>> ReadWarehouseNamesAsync(
        IEnumerable<int> warehouseNos,
        CancellationToken cancellationToken)
    {
        var nos = warehouseNos.Distinct().ToArray();
        if (nos.Length == 0)
        {
            return [];
        }

        const string sql = """
            SELECT dep_no, ISNULL(dep_adi, '')
            FROM dbo.DEPOLAR WITH (READUNCOMMITTED)
            WHERE dep_no IN (SELECT TRY_CONVERT(int, [value]) FROM OPENJSON(@warehouseNos));
            """;
        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@warehouseNos", JsonSerializer.Serialize(nos));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new Dictionary<int, string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetInt32(0)] = reader.GetString(1);
        }
        return result;
    }

    private async Task<IReadOnlyCollection<ZReportSourceRow>> ReadZReportRowsAsync(
        DateTime date,
        int? warehouseNo,
        CancellationToken cancellationToken)
    {
        const string sql = """
            WITH Reports AS
            (
                SELECT
                    report.TotalId,
                    report.CashRegisterNo,
                    report.ZNo,
                    report.BillNo,
                    report.GreatTotal,
                    report.IsSent,
                    mapping.BranchNo,
                    COUNT(*) OVER (PARTITION BY mapping.BranchNo, report.ZNo) AS BranchZNoCount
                FROM dbo.ZReportTotals AS report WITH (READUNCOMMITTED)
                INNER JOIN dbo.CashRegisterBranches AS mapping WITH (READUNCOMMITTED)
                    ON mapping.CashRegisterNo = report.CashRegisterNo
                WHERE report.Date >= @date
                  AND report.Date < @nextDate
                  AND (@warehouseNo IS NULL OR mapping.BranchNo = @warehouseNo)
            ),
            JournalDocuments AS
            (
                SELECT
                    movement.fis_sira_no AS SlipNo,
                    TRY_CONVERT(int, movement.fis_sorumluluk_kodu) AS WarehouseNo,
                    movement.fis_tic_evrak_sira AS DocumentNo,
                    LTRIM(RTRIM(ISNULL(movement.fis_tic_belgeno, ''))) AS ExternalDocumentNo,
                    SUM(CASE WHEN movement.fis_meblag0 > 0 THEN movement.fis_meblag0 ELSE 0 END) AS DebitTotal,
                    SUM(CASE WHEN movement.fis_meblag0 < 0 THEN -movement.fis_meblag0 ELSE 0 END) AS CreditTotal
                FROM dbo.MUHASEBE_FISLERI AS movement WITH (READUNCOMMITTED)
                WHERE movement.fis_tarih >= @date
                  AND movement.fis_tarih < @nextDate
                  AND movement.fis_ticari_tip = 2
                  AND movement.fis_ticari_evraktip = 63
                  AND movement.fis_aciklama1 = 'Z RAPORU'
                GROUP BY
                    movement.fis_sira_no,
                    TRY_CONVERT(int, movement.fis_sorumluluk_kodu),
                    movement.fis_tic_evrak_sira,
                    LTRIM(RTRIM(ISNULL(movement.fis_tic_belgeno, '')))
            )
            SELECT
                report.TotalId,
                report.BranchNo,
                ISNULL(warehouse.dep_adi, CONCAT('Depo ', report.BranchNo)) AS WarehouseName,
                report.CashRegisterNo,
                report.ZNo,
                report.BillNo,
                CONVERT(decimal(18, 2), ISNULL(report.GreatTotal, 0)) AS ReportAmount,
                report.IsSent,
                COUNT(journal.SlipNo) AS JournalDocumentCount,
                CONVERT(decimal(18, 2), ISNULL(SUM(journal.DebitTotal), 0)) AS DebitTotal,
                CONVERT(decimal(18, 2), ISNULL(SUM(journal.CreditTotal), 0)) AS CreditTotal
            FROM Reports AS report
            LEFT JOIN dbo.DEPOLAR AS warehouse WITH (READUNCOMMITTED)
                ON warehouse.dep_no = report.BranchNo
            LEFT JOIN JournalDocuments AS journal
                ON journal.WarehouseNo = report.BranchNo
               AND journal.ExternalDocumentNo = CONVERT(nvarchar(50), report.ZNo)
               AND
               (
                   journal.DocumentNo = CASE WHEN report.BillNo > 0 THEN report.BillNo ELSE report.ZNo END
                   OR report.BranchZNoCount = 1
               )
            GROUP BY
                report.TotalId,
                report.BranchNo,
                warehouse.dep_adi,
                report.CashRegisterNo,
                report.ZNo,
                report.BillNo,
                report.GreatTotal,
                report.IsSent
            ORDER BY report.BranchNo, report.CashRegisterNo, report.ZNo;
            """;

        await using var connection = CreateMikroConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = GetCommandTimeoutSeconds() };
        command.Parameters.AddWithValue("@date", date);
        command.Parameters.AddWithValue("@nextDate", date.AddDays(1));
        command.Parameters.Add("@warehouseNo", SqlDbType.Int).Value = warehouseNo ?? (object)DBNull.Value;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<ZReportSourceRow>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new ZReportSourceRow(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetInt32(5),
                reader.GetDecimal(6),
                reader.GetBoolean(7),
                reader.GetInt32(8),
                reader.GetDecimal(9),
                reader.GetDecimal(10)));
        }
        return rows;
    }

    private SqlConnection CreateMikroConnection() =>
        new(configuration.GetConnectionString("MikroConnection")
            ?? throw new InvalidOperationException("MikroConnection is not configured."));

    private SqlConnection CreateFurpaConnection() =>
        new(configuration.GetConnectionString("FurpaConnection")
            ?? throw new InvalidOperationException("FurpaConnection is not configured."));

    private SqlConnection CreateAuthConnection() =>
        new(configuration.GetConnectionString("AuthConnection")
            ?? throw new InvalidOperationException("AuthConnection is not configured."));

    private int GetCommandTimeoutSeconds() =>
        Math.Clamp(configuration.GetValue<int?>("DatabaseCommandTimeouts:MikroReadSeconds") ?? 120, 30, 600);

    private static (DateTime StartDate, DateTime EndDate) ValidateDateRange(DateTime startDate, DateTime endDate)
    {
        if (startDate == default || endDate == default)
        {
            throw new ArgumentException("Baslangic ve bitis tarihleri zorunludur.");
        }

        var start = startDate.Date;
        var end = endDate.Date;
        if (end < start)
        {
            throw new ArgumentException("Bitis tarihi baslangic tarihinden kucuk olamaz.");
        }

        if (end > DateTime.Today)
        {
            throw new ArgumentException("Gelecek tarih icin muhasebe analizi yapilamaz.");
        }

        if ((end - start).Days >= 31)
        {
            throw new ArgumentException("Tek sorguda en fazla 31 gunluk tarih araligi incelenebilir.");
        }

        return (start, end);
    }

    private static IReadOnlyCollection<PosMikroMutabakatItemDto> ApplyPavoFilters(
        IReadOnlyCollection<PosMikroMutabakatItemDto> items,
        string? status,
        string? search)
    {
        IEnumerable<PosMikroMutabakatItemDto> query = items;
        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(item => item.Status.Equals(status.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(item => item.InvoiceNo.Contains(term, StringComparison.OrdinalIgnoreCase)
                                        || item.ReceiptNumber.Contains(term, StringComparison.OrdinalIgnoreCase)
                                        || item.SourceUuid.Contains(term, StringComparison.OrdinalIgnoreCase)
                                        || item.OriginalSaleUuid.Contains(term, StringComparison.OrdinalIgnoreCase)
                                        || item.SourceKind.Contains(term, StringComparison.OrdinalIgnoreCase)
                                        || item.ExpectedSeries.Contains(term, StringComparison.OrdinalIgnoreCase)
                                        || item.ActualSeries.Contains(term, StringComparison.OrdinalIgnoreCase)
                                        || item.CashRegisterNo.Contains(term, StringComparison.OrdinalIgnoreCase)
                                        || item.WarehouseName.Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        return query.ToArray();
    }

    private static string ResolvePavoItemStatus(
        PavoSourceRow source,
        PavoTargetRow target,
        IReadOnlySet<string> duplicateInvoiceNos,
        IReadOnlySet<(int WarehouseNo, string ReceiptNo)> receiptCollisions,
        decimal sourceAmount)
    {
        var lineCountMismatch = source.SourceLineCount > 0
                                && source.SourceLineCount != target.StockMovementCount;
        var seriesMismatch = target.ActualSeries.Length > 0
                             && !target.ActualSeries.Equals(source.ExpectedSeries, StringComparison.OrdinalIgnoreCase);
        if (source.Uuid.Length == 0
            || source.SourceLineCount == 0
            || target.UuidDocumentCount != 1
            || target.StockMovementCount == 0
            || lineCountMismatch
            || seriesMismatch
            || Math.Abs(sourceAmount - target.CurrentAmount) > AmountTolerance)
        {
            return MonitoringStatus.Critical;
        }
        if ((source.SourceKind != PavoSourceKind.Refund && source.InvoiceNo.Length == 0)
            || duplicateInvoiceNos.Contains(source.InvoiceNo)
            || receiptCollisions.Contains((source.WarehouseNo, source.ReceiptNumber.ToUpperInvariant()))
            || !source.MarkedTransferred
            || source.WarehouseCodeConflict
            || source.CreatedAt.HasValue && source.ReceivedAt.HasValue
               && source.CreatedAt.Value.Date != source.ReceivedAt.Value.Date)
        {
            return MonitoringStatus.Warning;
        }
        return MonitoringStatus.Completed;
    }

    private static string ResolveZReportStatus(ZReportSourceRow row, DateTime businessDate, ICollection<string> issues)
    {
        if (row.JournalDocumentCount > 1)
        {
            issues.Add("Ayni Z raporu icin birden fazla Mikro muhasebe fisi bulundu.");
            return MonitoringStatus.Critical;
        }
        if (row.IsSent && row.JournalDocumentCount == 0)
        {
            issues.Add("Z raporu gonderildi isaretli ancak Mikro muhasebe fisi yok.");
            return MonitoringStatus.Critical;
        }
        if (row.JournalDocumentCount == 1)
        {
            if (Math.Abs(row.JournalDebitTotal - row.JournalCreditTotal) > AmountTolerance)
            {
                issues.Add("Muhasebe fisinin borc ve alacak toplami dengeli degil.");
                return MonitoringStatus.Critical;
            }
            if (!row.IsSent)
            {
                issues.Add("Mikro muhasebe fisi var ancak kaynak gonderildi isareti guncel degil.");
                return MonitoringStatus.Warning;
            }
            return MonitoringStatus.Completed;
        }

        var ageDays = Math.Max(0, (DateTime.Today - businessDate.Date).Days);
        issues.Add("Z raporu henuz Mikro muhasebe fisine donusmemis.");
        return ageDays >= 7
            ? MonitoringStatus.Critical
            : ageDays >= 3
                ? MonitoringStatus.Warning
                : MonitoringStatus.Waiting;
    }

    private static MuhasebePosStageDto BuildPavoStage(IGrouping<int, PosMikroMutabakatItemDto> group) =>
        new(
            WorstStatus(group.Select(item => item.Status).ToArray()),
            group.Count(),
            group.Sum(item => item.SourceAmount),
            group.Count(item => item.SourceMarkedTransferred),
            group.Sum(item => item.MikroCurrentDocumentCount),
            group.Sum(item => item.MikroCurrentAmount),
            group.Count(item => item.HasMikroStockMovement),
            group.Count(item => item.MikroCurrentDocumentCount == 0),
            group.Count(item => !item.HasMikroStockMovement),
            group.Count(item => item.SourceMarkedTransferred
                                && (item.MikroCurrentDocumentCount != 1
                                    || !item.HasMikroStockMovement
                                    || item.SourceLineCount != item.MikroStockMovementCount)),
            group.Count(item => item.SourceKind != PavoSourceKind.Refund && item.InvoiceNo.Length == 0),
            group.Count(item => item.Issues.Any(issue => issue.Contains("birden fazla Pavo", StringComparison.Ordinal))),
            group.Count(item => item.Issues.Any(issue => issue.Contains("birden fazla kasada", StringComparison.Ordinal))));

    private static MuhasebeLegacyPosStageDto BuildLegacyStage(
        KasaHareketSalesComparisonRowDto row,
        DateTime businessDate)
    {
        var hasDifference = Math.Abs(row.NetDifference) > AmountTolerance
                            || Math.Abs(row.CurrentStockDifference) > AmountTolerance;
        var status = hasDifference
            ? IsBeforeSla(businessDate, LegacyPosExpectedAt) ? MonitoringStatus.Waiting : MonitoringStatus.Critical
            : row.HasSourceDataWarning ? MonitoringStatus.Warning : MonitoringStatus.Completed;
        return new MuhasebeLegacyPosStageDto(
            status,
            row.NetTransferredTurnover,
            row.NetStockTurnover,
            row.CurrentAccountAmount,
            row.NetDifference,
            row.HasSourceDataWarning);
    }

    private static MuhasebeZReportStageDto BuildZReportStage(IGrouping<int, ZRaporYevmiyeMutabakatItemDto> group) =>
        new(
            WorstStatus(group.Select(item => item.Status).ToArray()),
            group.Count(),
            group.Sum(item => item.ReportAmount),
            group.Count(item => item.IsSent),
            group.Sum(item => item.JournalDocumentCount),
            group.Count(item => item.IsSent && item.JournalDocumentCount == 0),
            group.Count(item => item.JournalDocumentCount > 1));

    private static MuhasebePosStageDto ResolvePavoStage(
        IReadOnlyDictionary<int, MuhasebePosStageDto>? stages,
        int warehouseNo,
        string? error,
        DateTime businessDate) =>
        error is not null
            ? EmptyPavoStage(MonitoringStatus.SourceUnavailable)
            : stages?.GetValueOrDefault(warehouseNo)
              ?? EmptyPavoStage(IsBeforeSla(businessDate, PavoExpectedAt)
                  ? MonitoringStatus.Waiting
                  : MonitoringStatus.NotApplicable);

    private static MuhasebeLegacyPosStageDto ResolveLegacyStage(
        IReadOnlyDictionary<int, MuhasebeLegacyPosStageDto>? stages,
        int warehouseNo,
        string? error,
        DateTime businessDate) =>
        error is not null
            ? new MuhasebeLegacyPosStageDto(MonitoringStatus.SourceUnavailable, 0, 0, 0, 0, true)
            : stages?.GetValueOrDefault(warehouseNo)
              ?? new MuhasebeLegacyPosStageDto(
                  IsBeforeSla(businessDate, LegacyPosExpectedAt)
                      ? MonitoringStatus.Waiting
                      : MonitoringStatus.NotApplicable,
                  0, 0, 0, 0, false);

    private static MuhasebeZReportStageDto ResolveZReportStage(
        IReadOnlyDictionary<int, MuhasebeZReportStageDto>? stages,
        int warehouseNo,
        string? error) =>
        error is not null
            ? new MuhasebeZReportStageDto(MonitoringStatus.SourceUnavailable, 0, 0, 0, 0, 0, 0)
            : stages?.GetValueOrDefault(warehouseNo)
              ?? new MuhasebeZReportStageDto(MonitoringStatus.NotApplicable, 0, 0, 0, 0, 0, 0);

    private static MuhasebePosStageDto EmptyPavoStage(string status) =>
        new(status, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static string ResolveWarehouseName(
        int warehouseNo,
        PosMikroMutabakatDto? pavo,
        KasaHareketSalesComparisonDto? legacy,
        ZRaporYevmiyeMutabakatDto? zReport) =>
        pavo?.Items.FirstOrDefault(item => item.WarehouseNo == warehouseNo)?.WarehouseName
        ?? legacy?.Rows.FirstOrDefault(item => item.BranchNo == warehouseNo)?.BranchName
        ?? zReport?.Items.FirstOrDefault(item => item.WarehouseNo == warehouseNo)?.WarehouseName
        ?? $"Depo {warehouseNo}";

    private static IReadOnlyCollection<string> CollectIssues(params IEnumerable<string>?[] sources) =>
        sources.Where(source => source is not null)
            .SelectMany(source => source!)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .Take(10)
            .ToArray();

    private static string WorstStatus(params string[] statuses) =>
        statuses.OrderByDescending(StatusWeight).FirstOrDefault() ?? MonitoringStatus.NotApplicable;

    private static int StatusWeight(string status) => status switch
    {
        MonitoringStatus.SourceUnavailable => 5,
        MonitoringStatus.Critical => 4,
        MonitoringStatus.Warning => 3,
        MonitoringStatus.Waiting => 2,
        MonitoringStatus.Completed => 1,
        _ => 0
    };

    private static bool IsBeforeSla(DateTime businessDate, TimeSpan expectedAt) =>
        businessDate.Date == DateTime.Today && DateTime.Now.TimeOfDay < expectedAt;

    private static int ParseWarehouseNo(string value) =>
        int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : 0;

    internal static int ResolveWarehouseNo(string marketId, string branchNo)
    {
        var marketWarehouseNo = ParseWarehouseNo(marketId);
        return marketWarehouseNo > 0 ? marketWarehouseNo : ParseWarehouseNo(branchNo);
    }

    internal static bool HasWarehouseCodeConflict(string marketId, string branchNo)
    {
        var marketWarehouseNo = ParseWarehouseNo(marketId);
        var branchWarehouseNo = ParseWarehouseNo(branchNo);
        return marketWarehouseNo > 0 && branchWarehouseNo > 0 && marketWarehouseNo != branchWarehouseNo;
    }

    internal static string ResolveSourceKind(string customerCode, bool hasOpenAccountPayment) =>
        customerCode.Trim().Equals("111111", StringComparison.OrdinalIgnoreCase) && hasOpenAccountPayment
            ? PavoSourceKind.OpenAccount
            : PavoSourceKind.Sale;

    internal static string BuildExpectedSeries(string sourceKind, int warehouseNo) => sourceKind switch
    {
        PavoSourceKind.OpenAccount => $"ONL{warehouseNo}",
        PavoSourceKind.Refund => $"GPS{warehouseNo}",
        _ => $"PSF{warehouseNo}"
    };

    private static void ValidateDate(DateTime date)
    {
        if (date == default)
        {
            throw new ArgumentException("Tarih zorunludur.", nameof(date));
        }
        if (date.Date > DateTime.Today)
        {
            throw new ArgumentException("Gelecek tarih icin muhasebe mutabakati yapilamaz.", nameof(date));
        }
    }

    private sealed record CapturedResult<T>(T? Value, string? Error);

    private sealed record PavoSaleSourceRow(
        int Id,
        string Uuid,
        string MarketId,
        string WarehouseCode,
        string CashRegisterNo,
        string ReceiptNumber,
        string InvoiceNo,
        string DeviceSerialNo,
        double TotalPrice,
        bool MarkedTransferred,
        string Customer,
        DateTime? CreatedAt,
        DateTime? ReceivedAt);

    private sealed record PavoRefundSourceRow(
        string Uuid,
        string OriginalSaleUuid,
        string MarketId,
        string ReceiptNumber,
        double TotalPrice,
        bool MarkedTransferred,
        DateTime? CreatedAt,
        DateTime? ReceivedAt);

    private sealed record PavoSourceRow(
        string SourceKey,
        int Id,
        string Uuid,
        string SourceKind,
        string OriginalSaleUuid,
        int WarehouseNo,
        string CashRegisterNo,
        string ReceiptNumber,
        string InvoiceNo,
        string DeviceSerialNo,
        double TotalPrice,
        bool MarkedTransferred,
        string ExpectedSeries,
        int SourceLineCount,
        DateTime? CreatedAt,
        DateTime? ReceivedAt,
        bool WarehouseCodeConflict);

    private sealed record PavoTargetRow(
        string SourceKey,
        int UuidDocumentCount,
        decimal CurrentAmount,
        int StockMovementCount,
        string ActualSeries,
        int InvoiceCandidateCount);

    internal static class PavoSourceKind
    {
        public const string Sale = "Sale";
        public const string OpenAccount = "OpenAccount";
        public const string Refund = "Refund";
    }

    internal static class PavoMatchMethod
    {
        public const string Uuid = "Uuid";
        public const string InvoiceCandidate = "InvoiceCandidate";
        public const string None = "None";
    }

    private sealed record ZReportSourceRow(
        int TotalId,
        int WarehouseNo,
        string WarehouseName,
        string CashRegisterNo,
        int ZNo,
        int BillNo,
        decimal ReportAmount,
        bool IsSent,
        int JournalDocumentCount,
        decimal JournalDebitTotal,
        decimal JournalCreditTotal);

    private static class MonitoringStatus
    {
        public const string Completed = "Completed";
        public const string Waiting = "Waiting";
        public const string Warning = "Warning";
        public const string Critical = "Critical";
        public const string SourceUnavailable = "SourceUnavailable";
        public const string NotApplicable = "NotApplicable";
    }
}
