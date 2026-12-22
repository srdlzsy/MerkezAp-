namespace FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

public sealed record MuhasebeIzlemeRequest(DateTime Date, int? WarehouseNo);

public sealed record PosMikroMutabakatRequest(
    DateTime Date,
    int? WarehouseNo,
    string? Status,
    string? Search,
    int Take);

public sealed record MuhasebeGunlukKokpitDto(
    DateTime Date,
    DateTime GeneratedAtUtc,
    string DataSource,
    IReadOnlyCollection<string> Warnings,
    MuhasebeGunlukKokpitSummaryDto Summary,
    IReadOnlyCollection<MuhasebeGunlukKokpitRowDto> Rows);

public sealed record MuhasebeGunlukKokpitSummaryDto(
    int WarehouseCount,
    int CompletedCount,
    int WaitingCount,
    int WarningCount,
    int CriticalCount,
    int MissingPavoCurrentDocumentCount,
    int MissingPavoStockDocumentCount,
    int FalseTransferredCount,
    int ReceiptCollisionCount,
    int ZReportWithoutJournalCount);

public sealed record MuhasebeGunlukKokpitRowDto(
    int WarehouseNo,
    string WarehouseName,
    string OverallStatus,
    IReadOnlyCollection<string> Issues,
    MuhasebePosStageDto Pavo,
    MuhasebeLegacyPosStageDto LegacyPos,
    MuhasebeZReportStageDto ZReport);

public sealed record MuhasebePosStageDto(
    string Status,
    int SourceReceiptCount,
    decimal SourceAmount,
    int MarkedTransferredCount,
    int MikroCurrentDocumentCount,
    decimal MikroCurrentAmount,
    int MikroStockDocumentCount,
    int MissingCurrentDocumentCount,
    int MissingStockDocumentCount,
    int FalseTransferredCount,
    int NullInvoiceNoCount,
    int DuplicateInvoiceNoCount,
    int CrossRegisterReceiptCollisionCount);

public sealed record MuhasebeLegacyPosStageDto(
    string Status,
    decimal SourceAmount,
    decimal MikroStockAmount,
    decimal MikroCurrentAmount,
    decimal DifferenceAmount,
    bool SourceDataWarning);

public sealed record MuhasebeZReportStageDto(
    string Status,
    int ReportCount,
    decimal ReportAmount,
    int MarkedSentCount,
    int JournalCount,
    int SentWithoutJournalCount,
    int DuplicateJournalCount);

public sealed record PosMikroMutabakatDto(
    DateTime Date,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    PosMikroMutabakatSummaryDto Summary,
    IReadOnlyCollection<PosMikroMutabakatItemDto> Items);

public sealed record PosMikroMutabakatSummaryDto(
    int SourceReceiptCount,
    decimal SourceAmount,
    int CompleteCount,
    int MissingCurrentCount,
    int MissingStockCount,
    int FalseTransferredCount,
    int NullInvoiceNoCount,
    int DuplicateInvoiceNoCount,
    int ReceiptCollisionCount,
    int SaleCount,
    int OpenAccountCount,
    int RefundCount,
    int UuidMatchedCount,
    int InvoiceCandidateCount,
    int AckMissingCount,
    int PartialTargetCount,
    int SeriesMismatchCount);

public sealed record PosMikroMutabakatItemDto(
    int SourceId,
    DateTime BusinessDate,
    int WarehouseNo,
    string WarehouseName,
    string CashRegisterNo,
    string DeviceSerialNo,
    string ReceiptNumber,
    string InvoiceNo,
    string SourceUuid,
    decimal SourceAmount,
    bool SourceMarkedTransferred,
    int MikroCurrentDocumentCount,
    decimal MikroCurrentAmount,
    bool HasMikroStockMovement,
    string Status,
    IReadOnlyCollection<string> Issues,
    DateTime? ReceivedAt,
    string SourceKey,
    string SourceKind,
    string OriginalSaleUuid,
    string ExpectedSeries,
    string ActualSeries,
    string MatchMethod,
    int SourceLineCount,
    int MikroStockMovementCount,
    DateTime? SourceCreatedAt,
    bool WarehouseCodeConflict);

public sealed record ZRaporYevmiyeMutabakatDto(
    DateTime Date,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    ZRaporYevmiyeMutabakatSummaryDto Summary,
    IReadOnlyCollection<ZRaporYevmiyeMutabakatItemDto> Items);

public sealed record ZRaporYevmiyeMutabakatSummaryDto(
    int ReportCount,
    decimal ReportAmount,
    int WaitingCount,
    int WarningCount,
    int CriticalCount,
    int SentWithoutJournalCount,
    int DuplicateJournalCount);

public sealed record ZRaporYevmiyeMutabakatItemDto(
    int TotalId,
    DateTime BusinessDate,
    int WarehouseNo,
    string WarehouseName,
    string CashRegisterNo,
    int ZNo,
    int BillNo,
    decimal ReportAmount,
    bool IsSent,
    int JournalDocumentCount,
    decimal JournalDebitTotal,
    decimal JournalCreditTotal,
    string Status,
    IReadOnlyCollection<string> Issues);

public sealed record MuhasebeIzlemeAralikRequest(
    DateTime StartDate,
    DateTime EndDate,
    int? WarehouseNo);

public sealed record YevmiyeDetayRequest(
    DateTime Date,
    int? SlipNo,
    int? WarehouseNo,
    int? ZNo);

public sealed record DonemAnaliziDto(
    DateTime StartDate,
    DateTime EndDate,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    IReadOnlyCollection<string> Warnings,
    DonemAnaliziSummaryDto Summary,
    IReadOnlyCollection<DonemGunlukTrendItemDto> DailyTrend,
    IReadOnlyCollection<DonemSubeSaglikItemDto> WarehouseScores,
    IReadOnlyCollection<DonemIsiHaritasiRowDto> Heatmap,
    IReadOnlyCollection<DonemKapanisKontrolItemDto> CloseChecklist,
    bool IsComplete = true);

public sealed record DonemAnaliziSummaryDto(
    int DayCount,
    int WarehouseCount,
    decimal TotalSalesAmount,
    decimal TotalZReportAmount,
    decimal TotalJournalDebit,
    int AverageHealthScore,
    int CompletedCellCount,
    int WarningCellCount,
    int CriticalCellCount,
    int ChecklistReadyCount,
    int ChecklistTotalCount);

public sealed record DonemGunlukTrendItemDto(
    DateTime Date,
    decimal SalesAmount,
    decimal ZReportAmount,
    decimal JournalDebitAmount,
    int ZReportCount,
    int JournalCount,
    int CompletedWarehouseCount,
    int WarningWarehouseCount,
    int CriticalWarehouseCount);

public sealed record DonemSubeSaglikItemDto(
    int WarehouseNo,
    string WarehouseName,
    int HealthScore,
    string Status,
    decimal TotalSalesAmount,
    decimal TotalZReportAmount,
    int CompletedDays,
    int WarningDays,
    int CriticalDays,
    int MissingJournalDays,
    string TopIssue);

public sealed record DonemIsiHaritasiRowDto(
    int WarehouseNo,
    string WarehouseName,
    int HealthScore,
    IReadOnlyCollection<DonemIsiHaritasiCellDto> Cells);

public sealed record DonemIsiHaritasiCellDto(
    DateTime Date,
    string Status,
    int ZReportCount,
    int JournalCount,
    decimal ZReportAmount,
    string IssueSummary);

public sealed record DonemKapanisKontrolItemDto(
    string Code,
    string Title,
    string Category,
    string Status,
    int PassedCount,
    int IssueCount,
    decimal ImpactAmount,
    string Summary,
    string TargetTab);

public sealed record TahsilatBankaMutabakatDto(
    DateTime StartDate,
    DateTime EndDate,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    IReadOnlyCollection<string> Warnings,
    TahsilatBankaSummaryDto Summary,
    IReadOnlyCollection<BankaPosHavuzRowDto> BankPosRows,
    IReadOnlyCollection<NakitKasaHavuzRowDto> CashRows,
    IReadOnlyCollection<YemekPazaryeriHavuzRowDto> MealAndMarketplaceRows,
    bool IsComplete = true);

public sealed record TahsilatBankaSummaryDto(
    decimal BankPosZReportTotal,
    decimal BankPosSummaryTotal,
    decimal BankPosDifference,
    decimal BankAccounting108Total,
    decimal BankAccounting102Total,
    decimal BankCommission780Total,
    decimal CashZReportTotal,
    decimal CashOutflowSummaryTotal,
    decimal CashAccounting100Net,
    decimal CashDifference,
    decimal MealCardSummaryTotal,
    decimal MarketplaceSummaryTotal,
    decimal MealAndMarketplaceAccounting120Total,
    int IssueCount);

public sealed record BankaPosHavuzRowDto(
    string BankName,
    int? PaymentTypeNo,
    string AccountCode,
    int ValorDays,
    decimal ZReportAmount,
    decimal CashSummaryAmount,
    decimal DifferenceAmount,
    DateTime ExpectedSettlementDate,
    string Status,
    string Issue);

public sealed record NakitKasaHavuzRowDto(
    int WarehouseNo,
    string WarehouseName,
    decimal ZReportCashTotal,
    decimal CashSummaryOutflowTotal,
    decimal ExpectedNetCash,
    decimal Accounting100Debit,
    decimal Accounting100Credit,
    decimal DifferenceAmount,
    string Status,
    string Issue);

public sealed record YemekPazaryeriHavuzRowDto(
    string PoolType,
    int PaymentTypeNo,
    string PaymentName,
    string AccountCode,
    int SummaryRowCount,
    decimal SummaryAmount,
    decimal MikroCurrentAmount,
    decimal DifferenceAmount,
    string Status,
    string Issue);

public sealed record KdvMatrahMutabakatDto(
    DateTime StartDate,
    DateTime EndDate,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    IReadOnlyCollection<string> Warnings,
    KdvMatrahSummaryDto Summary,
    IReadOnlyCollection<KdvOranKarsilastirmaRowDto> RateComparisons,
    IReadOnlyCollection<KdvAltHesapRowDto> SubAccounts,
    bool IsComplete = true);

public sealed record KdvMatrahSummaryDto(
    decimal ZReportNetTotal,
    decimal ZReportTaxTotal,
    decimal MikroStockNetTotal,
    decimal MikroStockTaxTotal,
    decimal Journal600Total,
    decimal Journal391Total,
    decimal Journal191Total,
    decimal NetKdvPayable,
    decimal MaxTaxDifference,
    int FragmentedSubAccountCount,
    int AnomalyCount);

public sealed record KdvOranKarsilastirmaRowDto(
    int TaxRate,
    decimal ZReportNetAmount,
    decimal ZReportTaxAmount,
    decimal MikroStockNetAmount,
    decimal MikroStockTaxAmount,
    decimal Journal600Amount,
    decimal Journal391Amount,
    decimal ExpectedJournal391Amount,
    decimal ZToMikroTaxDiff,
    decimal MikroToJournalTaxDiff,
    decimal MatrahTo391Diff,
    string Status,
    string Issue);

public sealed record KdvAltHesapRowDto(
    string AccountCode,
    string GroupType,
    int LineCount,
    decimal DebitTotal,
    decimal CreditTotal,
    decimal NetAmount,
    bool IsNonStandardCode,
    string Note);

public sealed record EBelgeButunlukDto(
    DateTime StartDate,
    DateTime EndDate,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    IReadOnlyCollection<string> Warnings,
    EBelgeButunlukSummaryDto Summary,
    IReadOnlyCollection<EBelgeGelenFaturaIssueDto> InboxIssues,
    IReadOnlyCollection<EBelgeGelenFaturaItemDto> InboxItems,
    IReadOnlyCollection<EBelgeGidenFaturaIssueDto> OutgoingIssues,
    IReadOnlyCollection<EBelgeIrsaliyeIssueDto> EDespatchIssues,
    bool IsComplete = true);

public sealed record EBelgeButunlukSummaryDto(
    int InboxTotalCount,
    int InboxMatchedCount,
    decimal InboxMatchedTotalAmount,
    int InboxMissingInMikroCount,
    int InboxAmountMismatchCount,
    decimal InboxMissingTotalAmount,
    int OutgoingEInvoiceCount,
    int OutgoingMissingUuidCount,
    int EDespatchPendingCount,
    int EDespatchUnknownCount,
    int EDespatchNeedsReviewCount,
    int MikroEmptyDespatchNoCount);

public sealed record EBelgeGelenFaturaIssueDto(
    string InvoiceId,
    string Uuid,
    DateTime? InvoiceDate,
    string CustomerTitle,
    string CustomerVkn,
    decimal UyumsoftTotal,
    decimal MikroTotal,
    string Status,
    string Issue);

public sealed record EBelgeGelenFaturaItemDto(
    string InvoiceId,
    string Uuid,
    DateTime? InvoiceDate,
    string CustomerTitle,
    string CustomerVkn,
    decimal UyumsoftTotal,
    decimal MikroTotal,
    decimal DifferenceAmount,
    bool IsProcessedInUyumsoft,
    bool HasMikroRecord,
    string MikroDocumentNo,
    DateTime? MikroDocumentDate,
    string MatchCategory,
    string Status,
    string Issue);

public sealed record EBelgeGidenFaturaIssueDto(
    DateTime InvoiceDate,
    string DocumentSerie,
    int DocumentOrderNo,
    string DocumentNo,
    string CustomerCode,
    decimal Amount,
    string Uuid,
    string Status,
    string Issue);

public sealed record EBelgeIrsaliyeIssueDto(
    string DocumentKey,
    string DocumentNo,
    string Uuid,
    string SubmissionStatus,
    int AttemptCount,
    DateTime? CreatedAtUtc,
    string LastError,
    string Status,
    string Source);

public sealed record YevmiyeSaglikDto(
    DateTime StartDate,
    DateTime EndDate,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    IReadOnlyCollection<string> Warnings,
    YevmiyeSaglikSummaryDto Summary,
    IReadOnlyCollection<YevmiyeFisAnomaliRowDto> SlipAnomalies,
    IReadOnlyCollection<MizanTersBakiyeRowDto> ReverseBalances,
    bool IsComplete = true);

public sealed record YevmiyeSaglikSummaryDto(
    int TotalSlipCount,
    int TotalLineCount,
    decimal TotalDebit,
    decimal TotalCredit,
    int UnbalancedSlipCount,
    int ZeroOrEmptySlipCount,
    int DuplicateReferenceCount,
    int ReverseBalanceAccountCount,
    int LateModifiedSlipCount);

public sealed record YevmiyeFisAnomaliRowDto(
    DateTime SlipDate,
    int SlipNo,
    int? WarehouseNo,
    string ReferenceNo,
    string AnomalyType,
    int LineCount,
    decimal DebitTotal,
    decimal CreditTotal,
    decimal Difference,
    DateTime? LastUpdatedAt,
    string Status,
    string Issue);

public sealed record MizanTersBakiyeRowDto(
    string AccountCode,
    string AccountGroup,
    decimal PeriodDebit,
    decimal PeriodCredit,
    decimal NetBalance,
    string Status,
    string Issue);

public sealed record YevmiyeFisDetayDto(
    DateTime Date,
    int? SlipNo,
    int? WarehouseNo,
    int? ZNo,
    decimal TotalDebit,
    decimal TotalCredit,
    bool IsBalanced,
    IReadOnlyCollection<YevmiyeFisSatirDto> Lines);

public sealed record YevmiyeFisSatirDto(
    DateTime SlipDate,
    int SlipNo,
    int LineIndex,
    string AccountCode,
    string ResponsibilityCenter,
    string DocumentNo,
    int CommercialDocOrderNo,
    string Description,
    decimal Debit,
    decimal Credit,
    DateTime? LastUpdatedAt);

public sealed record StokLojistikEtkisiDto(
    DateTime StartDate,
    DateTime EndDate,
    DateTime GeneratedAtUtc,
    int? WarehouseNo,
    IReadOnlyCollection<string> Warnings,
    StokLojistikSummaryDto Summary,
    IReadOnlyCollection<YoldakiSevkRowDto> InTransitItems,
    IReadOnlyCollection<MalKabulIadeEtkiRowDto> ReceivingAndReturnItems,
    IReadOnlyCollection<AxataSenkronAnomaliRowDto> AxataIssues,
    bool IsComplete = true);

public sealed record StokLojistikSummaryDto(
    int InTransitDocumentCount,
    int DelayedInTransitCount,
    decimal InTransitTotalAmount,
    int UninvoicedReceivingCount,
    decimal UninvoicedReceivingAmount,
    int OpenCompanyReturnCount,
    decimal OpenCompanyReturnAmount,
    int AxataFailedCount,
    decimal TotalFinancialExposure);

public sealed record YoldakiSevkRowDto(
    DateTime DocumentDate,
    string DocumentSerie,
    int DocumentOrderNo,
    int SourceWarehouseNo,
    string SourceWarehouseName,
    int DaysInTransit,
    int LineCount,
    decimal TotalAmount,
    string Status,
    string Issue);

public sealed record MalKabulIadeEtkiRowDto(
    string MovementKind,
    DateTime DocumentDate,
    string DocumentSerie,
    int DocumentOrderNo,
    int WarehouseNo,
    string WarehouseName,
    string CustomerCode,
    int LineCount,
    decimal TotalAmount,
    string Status,
    string Issue);

public sealed record AxataSenkronAnomaliRowDto(
    string TaskCode,
    string DocumentKey,
    int FailureCount,
    DateTime? FirstFailedAtUtc,
    DateTime? LastFailedAtUtc,
    string LastError,
    string Status);
