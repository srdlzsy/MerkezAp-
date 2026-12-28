using System.Data;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Commands;
using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaSayimlari.Files;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari;
using FurpaMerkezApi.Infrastructure.Persistence.Furpa;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

namespace FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Commands;

public sealed class CashSummaryCommandsUseCase(
    MikroWriteDbContext mikroWriteDbContext,
    FurpaDbContext furpaDbContext,
    IOptions<MikroWriteOptions> mikroWriteOptions,
    IGetCashSummaryZReportTotalUseCase getCashSummaryZReportTotalUseCase,
    ILogger<CashSummaryCommandsUseCase>? logger = null)
    : ICashSummaryCommandsUseCase
{
    private const short MikroUserNo = 39;
    private const int FirstDocumentOrderNo = 1;
    private const int CashTotalPaymentTypeId = 500;
    private const int DefaultCashTotalSlipNumber = 1;
    private const int StoreExpensePaymentTypeStart = 110;
    private const int StoreExpensePaymentTypeEnd = 113;
    private const string CashTotalTypeName = "Nakit";
    private const string CashTotalDescription = "Nakit Toplam";
    private static readonly TimeSpan WriteQueueTimeout = TimeSpan.FromMinutes(3);

    public async Task<CreateCashSummaryResponse> CreateAsync(
        CreateCashSummaryRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);

        var options = mikroWriteOptions.Value;
        var now = DateTime.Now;
        var summaryDate = request.SummaryDate.Date;
        var documentSerie = BuildDocumentSerie(request.WarehouseNo, request.CashNo);
        var isNewCashRegister = await ResolveIsNewCashRegisterAsync(
            request.CashNo,
            request.CashRegisterNo,
            cancellationToken);
        var reportNumber = CashSummaryReportNumber.Normalize(request.ZReportNo, request.ReportNo, isNewCashRegister);
        request = request with { ZReportNo = reportNumber.ZReportNo, ReportNo = reportNumber.ReportNo };
        var banknoteLines = request.BanknoteMovements
            .Where(ShouldWriteBanknoteLine)
            .ToArray();
        var cashAmount = ResolveCashTotalAmount(request.PaymentTypes, banknoteLines);
        var paymentLines = request.PaymentTypes
            .Where(line => !IsCashPaymentLine(line))
            .Where(ShouldWritePaymentLine)
            .ToArray();
        var storeExpenseLines = request.StoreExpenses
            .Where(ShouldWriteStoreExpenseLine)
            .ToArray();
        var cashSlipNumber = ResolveCashSlipNumber(request.PaymentTypes, banknoteLines);
        var documentTotal = CalculateCreateDocumentTotal(
            paymentLines,
            storeExpenseLines,
            cashAmount);
        var summaryLines = paymentLines
            .Select(line => CreateSummaryEntity(request, line, documentTotal, now))
            .Concat(storeExpenseLines.Select(line => CreateSummaryEntity(request, line, documentTotal, now)))
            .Prepend(CreateCashTotalSummaryEntity(request, cashAmount, documentTotal, cashSlipNumber, now))
            .ToArray();
        var giftCheckLines = request.GiftCheckMovements
            .Where(ShouldWriteGiftCheckLine)
            .ToArray();
        await using var writeLock = await AcquireWriteLockAsync(cancellationToken);
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                await EnsureReportNumberAvailableAsync(
                    request.WarehouseNo, request.CashNo, summaryDate, reportNumber, null, null, cancellationToken);
                var documentOrderNo = await GetNextDocumentOrderNoAsync(documentSerie, cancellationToken);

                foreach (var summary in summaryLines)
                {
                    summary.DocumentSerie = documentSerie;
                    summary.DocumentOrderNo = documentOrderNo;
                }

                var customerMovementDocumentOrderNo = await GetNextCustomerMovementDocumentOrderNoAsync(cancellationToken);
                var customerMovementLines = await BuildCustomerMovementLinesAsync(summaryLines, cancellationToken);
                var banknoteEntities = banknoteLines
                    .Select(line => CreateBanknoteMovementEntity(request, line, documentSerie, documentOrderNo, now))
                    .ToArray();
                var giftCheckEntities = giftCheckLines
                    .Select(line => CreateGiftCheckMovementEntity(request, line, documentSerie, documentOrderNo, now))
                    .ToArray();
                var customerMovements = CashSummaryCustomerMovementFactory.CreateMovements(
                    summaryLines[0],
                    customerMovementLines,
                    request.ZTotalValue,
                    documentTotal,
                    customerMovementDocumentOrderNo,
                    now,
                    isNewCashRegister)
                    .ToArray();

                await mikroWriteDbContext.Summaries.AddRangeAsync(summaryLines, cancellationToken);
                await mikroWriteDbContext.BanknoteMovements.AddRangeAsync(banknoteEntities, cancellationToken);
                await mikroWriteDbContext.GiftCheckMovements.AddRangeAsync(giftCheckEntities, cancellationToken);
                await mikroWriteDbContext.CARI_HESAP_HAREKETLERIs.AddRangeAsync(customerMovements, cancellationToken);
                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new CreateCashSummaryResponse(
                    documentSerie,
                    documentOrderNo,
                    summaryDate,
                    request.WarehouseNo,
                    summaryLines.Length,
                    documentTotal,
                    options.ConnectionStringName);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });
    }

    public async Task<UpdateCashSummaryDetailsResponse> UpdateDetailsAsync(
        UpdateCashSummaryDetailsRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);

        await using var writeLock = await AcquireWriteLockAsync(cancellationToken);
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var existingSummaries = await mikroWriteDbContext.Summaries
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .OrderBy(item => item.Id)
                    .ToListAsync(cancellationToken);

                if (existingSummaries.Count == 0)
                {
                    throw new KeyNotFoundException("Cash summary detail was not found.");
                }

                var header = existingSummaries[0];
                var now = DateTime.Now;
                var cashAmount = await ResolveCashTotalAmountAsync(
                    request,
                    existingSummaries,
                    cancellationToken);
                var cashSlipNumber = await ResolveCashSlipNumberAsync(
                    request,
                    existingSummaries,
                    cancellationToken);
                var detailLines = request.Details
                    .Where(line => !IsCashDetailLine(line))
                    .Where(ShouldWriteDetailLine)
                    .ToArray();
                var totalAmount = CalculateDocumentTotal(detailLines, cashAmount);

                mikroWriteDbContext.Summaries.RemoveRange(existingSummaries);

                var updatedSummaries = detailLines
                    .Select(detail => new SummaryEntity
                    {
                        Id = Guid.NewGuid(),
                        DocumentSerie = header.DocumentSerie,
                        DocumentOrderNo = header.DocumentOrderNo,
                        CreateUser = MikroUserNo,
                        CreateDate = now,
                        UpdateUser = MikroUserNo,
                        UpdateDate = now,
                        CashNo = header.CashNo,
                        ZReportNo = header.ZReportNo,
                        ReportNo = header.ReportNo,
                        CashierNo = header.CashierNo,
                        ManagerNo = header.ManagerNo,
                        SummaryDate = header.SummaryDate,
                        Total = totalAmount,
                        PaymentTypeId = detail.PaymentTypeId,
                        Amount = detail.Amount,
                        WarehouseNo = header.WarehouseNo,
                        TypeName = NormalizeText(detail.TypeName),
                        AccountCode = NormalizeText(detail.AccountCode),
                        SlipNumber = detail.SlipNumber,
                        TerminalId = NormalizeText(detail.TerminalId),
                        Description = NormalizeText(detail.Description),
                        StoreExpenseType = ResolveStoreExpenseType(detail.PaymentTypeId)
                    })
                    .Prepend(CreateCashTotalSummaryEntity(header, cashAmount, totalAmount, cashSlipNumber, now))
                    .ToArray();

                await mikroWriteDbContext.Summaries.AddRangeAsync(updatedSummaries, cancellationToken);
                await RebuildCustomerMovementsAsync(
                    header,
                    updatedSummaries,
                    totalAmount,
                    now,
                    cancellationToken);
                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new UpdateCashSummaryDetailsResponse(
                    request.DocumentSerie,
                    request.DocumentOrderNo,
                    detailLines.Length,
                    totalAmount);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });
    }

    public async Task<UpdateCashSummaryHeaderResponse> UpdateHeaderAsync(
        UpdateCashSummaryHeaderRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);

        await using var writeLock = await AcquireWriteLockAsync(cancellationToken);
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var summaries = await mikroWriteDbContext.Summaries
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .OrderBy(item => item.Id)
                    .ToListAsync(cancellationToken);

                if (summaries.Count == 0)
                {
                    throw new KeyNotFoundException("Icmal kaydi bulunamadi.");
                }

                var header = summaries[0];
                var summaryDate = request.SummaryDate.Date;
                var customerMovements = await GetCustomerMovementsForCashSummaryAsync(
                    header.DocumentSerie, header.DocumentOrderNo, cancellationToken, header.SummaryDate);
                var isNewCashRegister = customerMovements.Count > 0
                    ? customerMovements.Any(item => item.cha_special1 == "1")
                    : await ResolveIsNewCashRegisterAsync(header.CashNo, null, cancellationToken);
                var reportNo = string.IsNullOrWhiteSpace(request.ReportNo) && request.ZReportNo == header.ZReportNo
                    ? header.ReportNo
                    : request.ReportNo;
                var reportNumber = CashSummaryReportNumber.Normalize(request.ZReportNo, reportNo, isNewCashRegister);
                await EnsureReportNumberAvailableAsync(
                    request.WarehouseNo, header.CashNo, summaryDate, reportNumber,
                    request.DocumentSerie, request.DocumentOrderNo, cancellationToken);

                var banknotes = await mikroWriteDbContext.BanknoteMovements
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .ToListAsync(cancellationToken);
                var giftChecks = await mikroWriteDbContext.GiftCheckMovements
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .ToListAsync(cancellationToken);
                var now = DateTime.Now;

                foreach (var summary in summaries)
                {
                    summary.ZReportNo = request.ZReportNo;
                    summary.ReportNo = reportNumber.ReportNo;
                    summary.SummaryDate = summaryDate;
                    summary.UpdateUser = MikroUserNo;
                    summary.UpdateDate = now;
                }

                foreach (var banknote in banknotes)
                {
                    banknote.SummaryDate = summaryDate;
                    banknote.UpdateUser = MikroUserNo;
                    banknote.UpdateDate = now;
                }

                foreach (var giftCheck in giftChecks)
                {
                    giftCheck.SummaryDate = summaryDate;
                }

                await RebuildCustomerMovementsAsync(
                    header,
                    summaries,
                    header.Total,
                    now,
                    cancellationToken,
                    request.ZTotalValue,
                    customerMovements);
                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new UpdateCashSummaryHeaderResponse(
                    request.DocumentSerie,
                    request.DocumentOrderNo,
                    request.ZReportNo,
                    Math.Round(request.ZTotalValue, 2),
                    summaryDate,
                    summaries.Count,
                    banknotes.Count,
                    giftChecks.Count,
                    reportNumber.ReportNo);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });
    }

    public async Task<UpdateCashSummaryBanknotesResponse> UpdateBanknotesAsync(
        UpdateCashSummaryBanknotesRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);

        await using var writeLock = await AcquireWriteLockAsync(cancellationToken);
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var existingSummaries = await mikroWriteDbContext.Summaries
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .OrderBy(item => item.Id)
                    .ToListAsync(cancellationToken);

                if (existingSummaries.Count == 0)
                {
                    throw new KeyNotFoundException("Cash summary was not found.");
                }

                var summaryHeader = existingSummaries[0];

                var existingBanknotes = await mikroWriteDbContext.BanknoteMovements
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .ToListAsync(cancellationToken);

                mikroWriteDbContext.BanknoteMovements.RemoveRange(existingBanknotes);

                var now = DateTime.Now;
                var updatedBanknotes = request.BanknoteMovements
                    .Where(item => item.Quantity > 0)
                    .Select(item => new BanknoteMovementEntity
                    {
                        Id = Guid.NewGuid(),
                        CreateUser = MikroUserNo,
                        CreateDate = summaryHeader.SummaryDate.Date,
                        UpdateUser = MikroUserNo,
                        UpdateDate = now,
                        DocumentSerie = request.DocumentSerie,
                        DocumentOrderNo = request.DocumentOrderNo,
                        SummaryDate = summaryHeader.SummaryDate,
                        WarehouseNo = request.WarehouseNo,
                        CashNo = summaryHeader.CashNo,
                        Value = item.Value,
                        BanknoteType = item.BanknoteType,
                        Quantity = item.Quantity,
                        Total = item.Total
                    })
                    .ToArray();
                var cashAmount = updatedBanknotes.Sum(item => item.Total);
                var cashSlipNumber = ResolveCashSlipNumber(updatedBanknotes);
                var totalAmount = CalculateDocumentTotal(existingSummaries, cashAmount);

                await mikroWriteDbContext.BanknoteMovements.AddRangeAsync(updatedBanknotes, cancellationToken);
                EnsureCashTotalSummary(existingSummaries, summaryHeader, cashAmount, totalAmount, cashSlipNumber, now);
                UpdateSummaryDocumentTotals(existingSummaries, totalAmount);
                await RebuildCustomerMovementsAsync(
                    summaryHeader,
                    existingSummaries,
                    totalAmount,
                    now,
                    cancellationToken);
                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new UpdateCashSummaryBanknotesResponse(
                    request.DocumentSerie,
                    request.DocumentOrderNo,
                    updatedBanknotes.Length,
                    cashAmount);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });
    }

    public async Task<UpdateCashSummaryGiftChecksResponse> UpdateGiftChecksAsync(
        UpdateCashSummaryGiftChecksRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);

        await using var writeLock = await AcquireWriteLockAsync(cancellationToken);
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var summaryHeader = await mikroWriteDbContext.Summaries
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .OrderBy(item => item.Id)
                    .FirstOrDefaultAsync(cancellationToken);

                if (summaryHeader is null)
                {
                    throw new KeyNotFoundException("Cash summary was not found.");
                }

                var existingGiftChecks = await mikroWriteDbContext.GiftCheckMovements
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .ToListAsync(cancellationToken);

                mikroWriteDbContext.GiftCheckMovements.RemoveRange(existingGiftChecks);

                var now = DateTime.Now;
                var updatedGiftChecks = request.GiftCheckMovements
                    .Where(item => item.Quantity > 0)
                    .Select(item => CreateGiftCheckMovementEntity(request, item, summaryHeader, now))
                    .ToArray();

                await mikroWriteDbContext.GiftCheckMovements.AddRangeAsync(updatedGiftChecks, cancellationToken);
                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new UpdateCashSummaryGiftChecksResponse(
                    request.DocumentSerie,
                    request.DocumentOrderNo,
                    updatedGiftChecks.Length,
                    updatedGiftChecks.Sum(item => item.Total));
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });
    }

    public async Task<DeleteCashSummaryResponse> DeleteAsync(
        DeleteCashSummaryRequest request,
        CancellationToken cancellationToken)
    {
        Validate(request);

        await using var writeLock = await AcquireWriteLockAsync(cancellationToken);
        var executionStrategy = mikroWriteDbContext.Database.CreateExecutionStrategy();

        return await executionStrategy.ExecuteAsync(async () =>
        {
            mikroWriteDbContext.ChangeTracker.Clear();
            await using var transaction = await mikroWriteDbContext.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            try
            {
                var summaries = await mikroWriteDbContext.Summaries
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .ToListAsync(cancellationToken);
                var banknotes = await mikroWriteDbContext.BanknoteMovements
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .ToListAsync(cancellationToken);
                var giftChecks = await mikroWriteDbContext.GiftCheckMovements
                    .Where(item =>
                        item.WarehouseNo == request.WarehouseNo &&
                        item.DocumentSerie == request.DocumentSerie &&
                        item.DocumentOrderNo == request.DocumentOrderNo)
                    .ToListAsync(cancellationToken);
                var summaryDate = summaries.Count > 0 ? summaries[0].SummaryDate : (DateTime?)null;
                var customerMovements = await GetCustomerMovementsForCashSummaryAsync(
                    request.DocumentSerie,
                    request.DocumentOrderNo,
                    cancellationToken,
                    summaryDate);

                mikroWriteDbContext.Summaries.RemoveRange(summaries);
                mikroWriteDbContext.BanknoteMovements.RemoveRange(banknotes);
                mikroWriteDbContext.GiftCheckMovements.RemoveRange(giftChecks);
                mikroWriteDbContext.CARI_HESAP_HAREKETLERIs.RemoveRange(customerMovements);
                await mikroWriteDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new DeleteCashSummaryResponse(
                    request.DocumentSerie,
                    request.DocumentOrderNo,
                    summaries.Count,
                    banknotes.Count,
                    giftChecks.Count,
                    customerMovements.Count);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        });
    }

    private async Task<IAsyncDisposable> AcquireWriteLockAsync(
        CancellationToken cancellationToken, [CallerMemberName] string operation = "")
    {
        var started = Stopwatch.GetTimestamp();
        var handle = await MikroDocumentSequenceLock.AcquireAsync(
            mikroWriteDbContext, "CashSummaryWrite", "Global", WriteQueueTimeout, cancellationToken);
        return new TimedWriteLock(handle, operation, logger, Stopwatch.GetElapsedTime(started));
    }

    private sealed class TimedWriteLock(
        IAsyncDisposable handle, string operation, ILogger<CashSummaryCommandsUseCase>? logger, TimeSpan wait)
        : IAsyncDisposable
    {
        private readonly long acquired = Stopwatch.GetTimestamp();

        public async ValueTask DisposeAsync()
        {
            await handle.DisposeAsync();
            var held = Stopwatch.GetElapsedTime(acquired);
            if ((wait + held).TotalSeconds >= 2)
            {
                logger?.LogInformation(
                    "Slow cash summary write. Operation={Operation}, QueueMs={QueueMs}, HeldMs={HeldMs}",
                    operation, (long)wait.TotalMilliseconds, (long)held.TotalMilliseconds);
            }
        }
    }

    private async Task<int> GetNextDocumentOrderNoAsync(
        string documentSerie,
        CancellationToken cancellationToken)
    {
        var currentMax = await mikroWriteDbContext.Summaries
            .Where(item => item.DocumentSerie == documentSerie)
            .MaxAsync(item => (int?)item.DocumentOrderNo, cancellationToken);

        return currentMax.HasValue ? currentMax.Value + 1 : FirstDocumentOrderNo;
    }

    private async Task EnsureReportNumberAvailableAsync(
        int warehouseNo, int cashNo, DateTime summaryDate, CashSummaryReportNumber reportNumber,
        string? excludedSerie, int? excludedOrderNo, CancellationToken cancellationToken)
    {
        var nextDate = summaryDate.AddDays(1);
        // Only this cash register's daily report identities are read, never payment amounts or history.
        var identities = await mikroWriteDbContext.Summaries.AsNoTracking()
            .Where(item => item.WarehouseNo == warehouseNo && item.CashNo == cashNo &&
                item.SummaryDate >= summaryDate && item.SummaryDate < nextDate &&
                (excludedSerie == null || item.DocumentSerie != excludedSerie || item.DocumentOrderNo != excludedOrderNo))
            .Select(item => new { ZReportNo = (int?)item.ZReportNo, item.ReportNo })
            .Distinct()
            .ToArrayAsync(cancellationToken);

        if (identities.Any(item => reportNumber.Matches(item.ZReportNo, item.ReportNo)))
            throw new InvalidOperationException(
                $"Kasa {cashNo} icin {summaryDate:dd.MM.yyyy} tarihli {reportNumber.ReportNo ?? reportNumber.ZReportNo.ToString(System.Globalization.CultureInfo.InvariantCulture)} rapor numarali baska bir icmal zaten var.");
    }

    private async Task<int> GetNextCustomerMovementDocumentOrderNoAsync(CancellationToken cancellationToken)
    {
        var currentMax = await mikroWriteDbContext.CARI_HESAP_HAREKETLERIs
            .Where(item =>
                item.cha_evrak_tip == CashSummaryCustomerMovementFactory.CustomerMovementDocumentType &&
                item.cha_evrakno_seri == CashSummaryCustomerMovementFactory.CustomerMovementDocumentSerie)
            .MaxAsync(item => item.cha_evrakno_sira, cancellationToken);

        return (currentMax ?? 0) + 1;
    }

    private async Task RebuildCustomerMovementsAsync(
        SummaryEntity header,
        IReadOnlyCollection<SummaryEntity> summaries,
        double totalAmount,
        DateTime now,
        CancellationToken cancellationToken,
        double? zTotalValueOverride = null,
        List<CARI_HESAP_HAREKETLERI>? existingCustomerMovements = null)
    {
        // On date edits use the rows loaded with the original date, before changing the header.
        existingCustomerMovements ??= await GetCustomerMovementsForCashSummaryAsync(
            header.DocumentSerie,
            header.DocumentOrderNo,
            cancellationToken,
            header.SummaryDate);
        var existingCustomerMovementDocumentOrderNo = existingCustomerMovements
            .Where(item => item.cha_evrakno_seri == CashSummaryCustomerMovementFactory.CustomerMovementDocumentSerie)
            .Select(item => item.cha_evrakno_sira)
            .FirstOrDefault(item => item.HasValue);
        var customerMovementDocumentOrderNo = existingCustomerMovementDocumentOrderNo ??
                                              await GetNextCustomerMovementDocumentOrderNoAsync(cancellationToken);
        var zTotalValue = zTotalValueOverride ??
                          CashSummaryCustomerMovementFactory.ResolveExistingZTotalValue(
                              existingCustomerMovements,
                              header.WarehouseNo);
        var isNewCashRegister = existingCustomerMovements.Count > 0
            ? existingCustomerMovements.Any(item => item.cha_special1 == "1")
            : await ResolveIsNewCashRegisterAsync(header.CashNo, null, cancellationToken);

        if (!isNewCashRegister && !zTotalValueOverride.HasValue && IsZero(zTotalValue))
        {
            zTotalValue = await ResolveZReportTotalValueAsync(header, cancellationToken);
        }

        var customerMovementLines = await BuildCustomerMovementLinesAsync(summaries, cancellationToken);
        var newCustomerMovements = CashSummaryCustomerMovementFactory.CreateMovements(
                header,
                customerMovementLines,
                zTotalValue,
                totalAmount,
                customerMovementDocumentOrderNo,
                now,
                isNewCashRegister)
            .ToArray();

        mikroWriteDbContext.CARI_HESAP_HAREKETLERIs.RemoveRange(existingCustomerMovements);
        await mikroWriteDbContext.CARI_HESAP_HAREKETLERIs.AddRangeAsync(newCustomerMovements, cancellationToken);
    }

    private async Task<bool> ResolveIsNewCashRegisterAsync(
        int cashNo,
        string? requestedCashRegisterNo,
        CancellationToken cancellationToken)
    {
        var normalizedRequestedNo = requestedCashRegisterNo?.Trim();
        var furpaCashRegisterNos = await furpaDbContext.CashRegisterDetails
            .AsNoTracking()
            .Where(item => item.CashNo == cashNo && item.CashRegisterNo != null)
            .OrderBy(item => item.Id)
            .Select(item => item.CashRegisterNo)
            .ToArrayAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(normalizedRequestedNo))
        {
            var belongsToCash = furpaCashRegisterNos
                .Any(item => string.Equals(
                    normalizedRequestedNo,
                    item?.Trim(),
                    StringComparison.OrdinalIgnoreCase));

            if (!belongsToCash)
            {
                throw new ArgumentException(
                    $"Secilen terminal numarasi ({normalizedRequestedNo}) kasa {cashNo} ile eslesmiyor.",
                    nameof(requestedCashRegisterNo));
            }
        }

        var resolvedCashRegisterNo = normalizedRequestedNo ??
                                     furpaCashRegisterNos.FirstOrDefault()?.Trim();

        return resolvedCashRegisterNo?.StartsWith("PAV", StringComparison.OrdinalIgnoreCase) == true;
    }

    private async Task<List<CARI_HESAP_HAREKETLERI>> GetCustomerMovementsForCashSummaryAsync(
        string documentSerie,
        int documentOrderNo,
        CancellationToken cancellationToken,
        DateTime? summaryDate = null)
    {
        var legacyDescription = CashSummaryCustomerMovementFactory.BuildLegacyDescription(
            documentSerie,
            documentOrderNo);

        var query = mikroWriteDbContext.CARI_HESAP_HAREKETLERIs
            .Where(item =>
                item.cha_evrak_tip == CashSummaryCustomerMovementFactory.CustomerMovementDocumentType &&
                ((item.cha_evrakno_seri == CashSummaryCustomerMovementFactory.CustomerMovementDocumentSerie &&
                  item.cha_aciklama == legacyDescription) ||
                 (item.cha_evrakno_seri == documentSerie &&
                  item.cha_evrakno_sira == documentOrderNo)));

        if (summaryDate.HasValue && summaryDate.Value > DateTime.MinValue)
        {
            var minDate = summaryDate.Value.Date.AddDays(-60);
            var maxDate = summaryDate.Value.Date.AddDays(60);
            query = query.Where(item => item.cha_tarihi >= minDate && item.cha_tarihi <= maxDate);
        }

        return await query.ToListAsync(cancellationToken);
    }

    private async Task<IReadOnlyCollection<CashSummaryCustomerMovementLine>> BuildCustomerMovementLinesAsync(
        IEnumerable<SummaryEntity> summaries,
        CancellationToken cancellationToken)
    {
        var summaryLines = summaries.ToArray();
        var paymentTypeNos = summaryLines
            .Where(item => item.PaymentTypeId < 100)
            .Select(item => item.PaymentTypeId)
            .Distinct()
            .ToArray();
        var accountCodes = paymentTypeNos.Length == 0
            ? new Dictionary<int, string>()
            : await furpaDbContext.PaymentTypes
                .AsNoTracking()
                .Where(item => paymentTypeNos.Contains(item.PaymentTypeNo))
                .ToDictionaryAsync(
                    item => item.PaymentTypeNo,
                    item => item.AccountCode ?? string.Empty,
                    cancellationToken);
        var lines = new List<CashSummaryCustomerMovementLine>();

        foreach (var summary in summaryLines.Where(item => item.PaymentTypeId < 100))
        {
            var accountCode = !string.IsNullOrWhiteSpace(summary.AccountCode)
                ? summary.AccountCode
                : accountCodes.GetValueOrDefault(summary.PaymentTypeId, string.Empty);

            lines.Add(new CashSummaryCustomerMovementLine(
                summary.PaymentTypeId,
                accountCode,
                Math.Round(summary.Amount, 2)));
        }

        var cashAmount = summaryLines
            .Where(IsCashSummary)
            .Sum(item => item.Amount);

        if (!IsZero(cashAmount))
        {
            lines.Add(new CashSummaryCustomerMovementLine(
                CashSummaryCustomerMovementFactory.CashPaymentTypeNo,
                CashSummaryCustomerMovementFactory.ZDifferenceAccountCode,
                Math.Round(cashAmount, 2)));
        }

        return lines;
    }

    private async Task<double> ResolveZReportTotalValueAsync(
        SummaryEntity header,
        CancellationToken cancellationToken)
    {
        try
        {
            var zTotalValue = await getCashSummaryZReportTotalUseCase.ExecuteAsync(
                new ZReportValueRequest(
                    header.WarehouseNo,
                    header.DocumentSerie,
                    header.ZReportNo,
                    header.CashNo),
                cancellationToken);

            return zTotalValue > 0d ? Math.Round(zTotalValue, 2) : 0d;
        }
        catch (IOException)
        {
            return 0d;
        }
        catch (UnauthorizedAccessException)
        {
            return 0d;
        }
    }

    private async Task<double> ResolveCashTotalAmountAsync(
        UpdateCashSummaryDetailsRequest request,
        IReadOnlyCollection<SummaryEntity> existingSummaries,
        CancellationToken cancellationToken)
    {
        var banknoteTotal = await GetBanknoteTotalAsync(
            request.WarehouseNo,
            request.DocumentSerie,
            request.DocumentOrderNo,
            cancellationToken);

        if (!IsZero(banknoteTotal))
        {
            return banknoteTotal;
        }

        var existingCashTotal = existingSummaries
            .Where(IsCashSummary)
            .Sum(item => item.Amount);

        if (!IsZero(existingCashTotal))
        {
            return existingCashTotal;
        }

        return request.Details
            .Where(IsCashDetailLine)
            .Sum(item => item.Amount);
    }

    private async Task<double> GetBanknoteTotalAsync(
        int warehouseNo,
        string documentSerie,
        int documentOrderNo,
        CancellationToken cancellationToken)
    {
        var total = await mikroWriteDbContext.BanknoteMovements
            .Where(item =>
                item.WarehouseNo == warehouseNo &&
                item.DocumentSerie == documentSerie &&
                item.DocumentOrderNo == documentOrderNo)
            .SumAsync(item => (double?)item.Total, cancellationToken);

        return total ?? 0d;
    }

    private async Task<int> ResolveCashSlipNumberAsync(
        UpdateCashSummaryDetailsRequest request,
        IReadOnlyCollection<SummaryEntity> existingSummaries,
        CancellationToken cancellationToken)
    {
        var banknoteQuantity = await GetBanknoteQuantityAsync(
            request.WarehouseNo,
            request.DocumentSerie,
            request.DocumentOrderNo,
            cancellationToken);

        if (banknoteQuantity > 0)
        {
            return banknoteQuantity;
        }

        var existingCashSlipNumber = existingSummaries
            .Where(IsCashSummary)
            .Sum(item => item.SlipNumber);

        if (existingCashSlipNumber > 0)
        {
            return existingCashSlipNumber;
        }

        return request.Details
            .Where(IsCashDetailLine)
            .Sum(item => item.SlipNumber);
    }

    private async Task<int> GetBanknoteQuantityAsync(
        int warehouseNo,
        string documentSerie,
        int documentOrderNo,
        CancellationToken cancellationToken)
    {
        var quantity = await mikroWriteDbContext.BanknoteMovements
            .Where(item =>
                item.WarehouseNo == warehouseNo &&
                item.DocumentSerie == documentSerie &&
                item.DocumentOrderNo == documentOrderNo)
            .SumAsync(item => (int?)item.Quantity, cancellationToken);

        return quantity ?? 0;
    }

    private void EnsureCashTotalSummary(
        List<SummaryEntity> summaries,
        SummaryEntity header,
        double cashAmount,
        double documentTotal,
        int cashSlipNumber,
        DateTime now)
    {
        var cashSummaries = summaries
            .Where(IsCashSummary)
            .ToArray();
        var cashSummary = cashSummaries.FirstOrDefault();

        if (cashSummary is null)
        {
            cashSummary = CreateCashTotalSummaryEntity(header, cashAmount, documentTotal, cashSlipNumber, now);
            summaries.Add(cashSummary);
            mikroWriteDbContext.Summaries.Add(cashSummary);
        }
        else
        {
            ApplyCashTotalSummary(cashSummary, header, cashAmount, documentTotal, cashSlipNumber, now);
        }

        foreach (var duplicate in cashSummaries.Skip(1))
        {
            summaries.Remove(duplicate);
            mikroWriteDbContext.Summaries.Remove(duplicate);
        }
    }

    private static void UpdateSummaryDocumentTotals(
        IEnumerable<SummaryEntity> summaries,
        double documentTotal)
    {
        foreach (var summary in summaries)
        {
            summary.Total = documentTotal;
        }
    }

    private static double ResolveCashTotalAmount(
        IEnumerable<CreateCashSummaryPaymentLineRequest> paymentLines,
        IEnumerable<CreateCashSummaryBanknoteLineRequest> banknoteLines)
    {
        var banknoteTotal = banknoteLines.Sum(item => item.Total);

        return !IsZero(banknoteTotal)
            ? banknoteTotal
            : paymentLines
                .Where(IsCashPaymentLine)
                .Sum(item => item.AmountValue);
    }

    private static double CalculateCreateDocumentTotal(
        IEnumerable<CreateCashSummaryPaymentLineRequest> paymentLines,
        IEnumerable<CreateCashSummaryStoreExpenseLineRequest> storeExpenseLines,
        double cashAmount) =>
        cashAmount +
        paymentLines
            .Where(ShouldCountInDocumentTotal)
            .Sum(item => item.AmountValue) +
        storeExpenseLines.Sum(item => item.AmountValue);

    private static double CalculateDocumentTotal(
        IEnumerable<UpdateCashSummaryDetailLineRequest> detailLines,
        double cashAmount) =>
        cashAmount + detailLines
            .Where(ShouldCountInDocumentTotal)
            .Sum(item => item.Amount);

    private static double CalculateDocumentTotal(
        IEnumerable<SummaryEntity> summaries,
        double cashAmount) =>
        cashAmount + summaries
            .Where(item => !IsCashSummary(item) && ShouldCountInDocumentTotal(item))
            .Sum(item => item.Amount);

    private static bool ShouldCountInDocumentTotal(UpdateCashSummaryDetailLineRequest line) =>
        line.PaymentTypeId < 100 ||
        IsStoreExpensePaymentType(line.PaymentTypeId);

    private static bool ShouldCountInDocumentTotal(CreateCashSummaryPaymentLineRequest line) =>
        line.PaymentTypeNo < 100 &&
        !CashSummaryCategoryMatcher.IsStoreExpensePaymentType(line.PaymentName);

    private static bool ShouldCountInDocumentTotal(SummaryEntity line) =>
        line.PaymentTypeId < 100 ||
        line.StoreExpenseType is not null ||
        IsStoreExpensePaymentType(line.PaymentTypeId);

    private static bool IsCashPaymentLine(CreateCashSummaryPaymentLineRequest line) =>
        line.PaymentTypeNo == CashTotalPaymentTypeId ||
        CashSummaryCategoryMatcher.IsCashPaymentType(line.PaymentName);

    private static bool ShouldWritePaymentLine(CreateCashSummaryPaymentLineRequest line) =>
        !IsZero(line.AmountValue) || line.SlipNumber != 0;

    private static bool ShouldWriteDetailLine(UpdateCashSummaryDetailLineRequest line) =>
        !IsZero(line.Amount) || line.SlipNumber != 0;

    private static bool ShouldWriteStoreExpenseLine(CreateCashSummaryStoreExpenseLineRequest line) =>
        !IsZero(line.AmountValue);

    private static bool ShouldWriteBanknoteLine(CreateCashSummaryBanknoteLineRequest line) =>
        line.Quantity > 0 || !IsZero(line.Total);

    private static bool ShouldWriteGiftCheckLine(CreateCashSummaryGiftCheckLineRequest line) =>
        line.Quantity > 0 || !IsZero(line.Total);

    internal static bool IsCashDetailLine(UpdateCashSummaryDetailLineRequest line) =>
        line.PaymentTypeId == CashTotalPaymentTypeId ||
        (line.PaymentTypeId == 0 && CashSummaryCategoryMatcher.IsCashPaymentType(line.TypeName));

    private static bool IsCashSummary(SummaryEntity item) =>
        item.PaymentTypeId == CashTotalPaymentTypeId;

    private static int? ResolveStoreExpenseType(int paymentTypeId) =>
        IsStoreExpensePaymentType(paymentTypeId)
            ? paymentTypeId
            : null;

    private static bool IsStoreExpensePaymentType(int paymentTypeId) =>
        paymentTypeId is >= StoreExpensePaymentTypeStart and <= StoreExpensePaymentTypeEnd;

    private static string BuildDocumentSerie(int warehouseNo, int cashNo) =>
        $"F{warehouseNo}.{cashNo}";

    private static bool IsZero(double value) =>
        Math.Abs(value) < 0.000_001d;

    private static int ResolveCashSlipNumber(
        IEnumerable<CreateCashSummaryPaymentLineRequest> paymentLines,
        IEnumerable<CreateCashSummaryBanknoteLineRequest> banknoteLines)
    {
        var banknoteQuantity = banknoteLines.Sum(item => item.Quantity);

        if (banknoteQuantity > 0)
        {
            return banknoteQuantity;
        }

        return paymentLines
            .Where(IsCashPaymentLine)
            .Sum(item => item.SlipNumber);
    }

    private static int ResolveCashSlipNumber(IEnumerable<BanknoteMovementEntity> banknoteLines) =>
        banknoteLines.Sum(item => item.Quantity);

    private static int ResolveCashSummarySlipNumber(double cashAmount, int cashSlipNumber)
    {
        if (IsZero(cashAmount))
        {
            return 0;
        }

        return cashSlipNumber > 0 ? cashSlipNumber : DefaultCashTotalSlipNumber;
    }

    private static SummaryEntity CreateCashTotalSummaryEntity(
        CreateCashSummaryRequest request,
        double cashAmount,
        double documentTotal,
        int cashSlipNumber,
        DateTime now) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreateUser = MikroUserNo,
            CreateDate = now,
            UpdateUser = MikroUserNo,
            UpdateDate = now,
            CashNo = request.CashNo,
            ZReportNo = request.ZReportNo,
            ReportNo = request.ReportNo,
            CashierNo = request.CashierNo,
            ManagerNo = request.ManagerNo,
            SummaryDate = request.SummaryDate.Date,
            Total = documentTotal,
            PaymentTypeId = CashTotalPaymentTypeId,
            Amount = cashAmount,
            WarehouseNo = request.WarehouseNo,
            TypeName = CashTotalTypeName,
            AccountCode = string.Empty,
            SlipNumber = ResolveCashSummarySlipNumber(cashAmount, cashSlipNumber),
            TerminalId = string.Empty,
            Description = CashTotalDescription,
            StoreExpenseType = null
        };

    private static SummaryEntity CreateCashTotalSummaryEntity(
        SummaryEntity header,
        double cashAmount,
        double documentTotal,
        int cashSlipNumber,
        DateTime now)
    {
        var summary = new SummaryEntity();
        ApplyCashTotalSummary(summary, header, cashAmount, documentTotal, cashSlipNumber, now);
        return summary;
    }

    private static void ApplyCashTotalSummary(
        SummaryEntity summary,
        SummaryEntity header,
        double cashAmount,
        double documentTotal,
        int cashSlipNumber,
        DateTime now)
    {
        summary.DocumentSerie = header.DocumentSerie;
        summary.DocumentOrderNo = header.DocumentOrderNo;
        if (summary.Id == Guid.Empty)
        {
            summary.Id = Guid.NewGuid();
        }

        summary.CreateUser = MikroUserNo;
        summary.CreateDate = now;
        summary.UpdateUser = MikroUserNo;
        summary.UpdateDate = now;
        summary.CashNo = header.CashNo;
        summary.ZReportNo = header.ZReportNo;
        summary.ReportNo = header.ReportNo;
        summary.CashierNo = header.CashierNo;
        summary.ManagerNo = header.ManagerNo;
        summary.SummaryDate = header.SummaryDate;
        summary.Total = documentTotal;
        summary.PaymentTypeId = CashTotalPaymentTypeId;
        summary.Amount = cashAmount;
        summary.WarehouseNo = header.WarehouseNo;
        summary.TypeName = CashTotalTypeName;
        summary.AccountCode = string.Empty;
        summary.SlipNumber = ResolveCashSummarySlipNumber(cashAmount, cashSlipNumber);
        summary.TerminalId = string.Empty;
        summary.Description = CashTotalDescription;
        summary.StoreExpenseType = null;
    }

    private static SummaryEntity CreateSummaryEntity(
        CreateCashSummaryRequest request,
        CreateCashSummaryPaymentLineRequest line,
        double documentTotal,
        DateTime now) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreateUser = MikroUserNo,
            CreateDate = now,
            UpdateUser = MikroUserNo,
            UpdateDate = now,
            CashNo = request.CashNo,
            ZReportNo = request.ZReportNo,
            ReportNo = request.ReportNo,
            CashierNo = request.CashierNo,
            ManagerNo = request.ManagerNo,
            SummaryDate = request.SummaryDate.Date,
            Total = documentTotal,
            PaymentTypeId = line.PaymentTypeNo,
            Amount = line.AmountValue,
            WarehouseNo = request.WarehouseNo,
            TypeName = NormalizeText(line.PaymentName),
            AccountCode = NormalizeText(line.AccountCode),
            SlipNumber = line.SlipNumber,
            TerminalId = NormalizeText(line.TerminalId),
            Description = string.Empty,
            StoreExpenseType = null
        };

    private static SummaryEntity CreateSummaryEntity(
        CreateCashSummaryRequest request,
        CreateCashSummaryStoreExpenseLineRequest line,
        double documentTotal,
        DateTime now) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreateUser = MikroUserNo,
            CreateDate = now,
            UpdateUser = MikroUserNo,
            UpdateDate = now,
            CashNo = request.CashNo,
            ZReportNo = request.ZReportNo,
            ReportNo = request.ReportNo,
            CashierNo = request.CashierNo,
            ManagerNo = request.ManagerNo,
            SummaryDate = request.SummaryDate.Date,
            Total = documentTotal,
            PaymentTypeId = line.StoreExpenseType,
            Amount = line.AmountValue,
            WarehouseNo = request.WarehouseNo,
            TypeName = NormalizeText(string.IsNullOrWhiteSpace(line.Description) ? "StoreExpense" : line.Description),
            AccountCode = string.Empty,
            SlipNumber = 1,
            TerminalId = string.Empty,
            Description = NormalizeText(line.Description),
            StoreExpenseType = line.StoreExpenseType
        };

    private static BanknoteMovementEntity CreateBanknoteMovementEntity(
        CreateCashSummaryRequest request,
        CreateCashSummaryBanknoteLineRequest line,
        string documentSerie,
        int documentOrderNo,
        DateTime now) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreateUser = MikroUserNo,
            CreateDate = request.SummaryDate.Date,
            UpdateUser = MikroUserNo,
            UpdateDate = now,
            DocumentSerie = documentSerie,
            DocumentOrderNo = documentOrderNo,
            SummaryDate = request.SummaryDate.Date,
            WarehouseNo = request.WarehouseNo,
            CashNo = request.CashNo,
            Value = line.Value,
            BanknoteType = line.BanknoteType,
            Quantity = line.Quantity,
            Total = line.Total
        };

    private static GiftCheckMovementEntity CreateGiftCheckMovementEntity(
        CreateCashSummaryRequest request,
        CreateCashSummaryGiftCheckLineRequest line,
        string documentSerie,
        int documentOrderNo,
        DateTime now) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreateDate = now,
            DocumentSerie = documentSerie,
            DocumentOrderNo = documentOrderNo,
            SummaryDate = request.SummaryDate.Date,
            WarehouseNo = request.WarehouseNo,
            CashNo = request.CashNo,
            Value = line.Value,
            GiftCheckType = line.GiftCheckType,
            Quantity = line.Quantity,
            Total = line.Total
        };

    private static GiftCheckMovementEntity CreateGiftCheckMovementEntity(
        UpdateCashSummaryGiftChecksRequest request,
        UpdateCashSummaryGiftCheckLineRequest line,
        SummaryEntity header,
        DateTime now) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreateDate = now,
            DocumentSerie = request.DocumentSerie,
            DocumentOrderNo = request.DocumentOrderNo,
            SummaryDate = header.SummaryDate,
            WarehouseNo = request.WarehouseNo,
            CashNo = header.CashNo,
            Value = line.Value,
            GiftCheckType = line.GiftCheckType,
            Quantity = line.Quantity,
            Total = line.Total
        };

    private static void Validate(CreateCashSummaryRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (request.CashNo <= 0 || request.ZReportNo < 0 || request.CashierNo <= 0 || request.ManagerNo <= 0)
        {
            throw new ArgumentException("Cash, Z report, cashier and manager values must be valid.");
        }

        if (request.SummaryDate == default)
        {
            throw new ArgumentException("Summary date is required.", nameof(request.SummaryDate));
        }

        if (request.PaymentTypes.Count == 0 &&
            request.StoreExpenses.Count == 0 &&
            request.BanknoteMovements.Count == 0)
        {
            throw new ArgumentException("At least one summary detail line is required.");
        }

        foreach (var line in request.BanknoteMovements)
        {
            CreateQuantityLimits.EnsureWithinMaximum(line.Quantity, nameof(request.BanknoteMovements));
        }

        foreach (var line in request.GiftCheckMovements)
        {
            CreateQuantityLimits.EnsureWithinMaximum(line.Quantity, nameof(request.GiftCheckMovements));
        }
    }

    private static void Validate(UpdateCashSummaryDetailsRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (string.IsNullOrWhiteSpace(request.DocumentSerie))
        {
            throw new ArgumentException("Document serie is required.", nameof(request.DocumentSerie));
        }

        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentException("Document order no can not be negative.", nameof(request.DocumentOrderNo));
        }

        if (request.Details.Count == 0)
        {
            throw new ArgumentException("At least one detail line is required.", nameof(request.Details));
        }
    }

    private static void Validate(UpdateCashSummaryHeaderRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Depo numarasi sifirdan buyuk olmalidir.", nameof(request.WarehouseNo));
        }

        if (string.IsNullOrWhiteSpace(request.DocumentSerie))
        {
            throw new ArgumentException("Evrak serisi zorunludur.", nameof(request.DocumentSerie));
        }

        if (request.DocumentOrderNo < 0 || request.ZReportNo < 0)
        {
            throw new ArgumentException("Evrak sira ve Z rapor numarasi negatif olamaz.");
        }

        if (request.SummaryDate == default)
        {
            throw new ArgumentException("Icmal tarihi zorunludur.", nameof(request.SummaryDate));
        }

        if (!double.IsFinite(request.ZTotalValue) || request.ZTotalValue < 0d)
        {
            throw new ArgumentException("Z rapor toplami sifir veya pozitif gecerli bir tutar olmalidir.", nameof(request.ZTotalValue));
        }
    }

    private static void Validate(UpdateCashSummaryBanknotesRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (string.IsNullOrWhiteSpace(request.DocumentSerie))
        {
            throw new ArgumentException("Document serie is required.", nameof(request.DocumentSerie));
        }

        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentException("Document order no can not be negative.", nameof(request.DocumentOrderNo));
        }
    }

    private static void Validate(UpdateCashSummaryGiftChecksRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (string.IsNullOrWhiteSpace(request.DocumentSerie))
        {
            throw new ArgumentException("Document serie is required.", nameof(request.DocumentSerie));
        }

        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentException("Document order no can not be negative.", nameof(request.DocumentOrderNo));
        }
    }

    private static void Validate(DeleteCashSummaryRequest request)
    {
        if (request.WarehouseNo <= 0)
        {
            throw new ArgumentException("Warehouse no must be greater than zero.", nameof(request.WarehouseNo));
        }

        if (string.IsNullOrWhiteSpace(request.DocumentSerie))
        {
            throw new ArgumentException("Document serie is required.", nameof(request.DocumentSerie));
        }

        if (request.DocumentOrderNo < 0)
        {
            throw new ArgumentException("Document order no can not be negative.", nameof(request.DocumentOrderNo));
        }
    }

    private static string NormalizeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
}
