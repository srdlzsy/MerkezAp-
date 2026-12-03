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
    int ReceiptCollisionCount);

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
    DateTime? ReceivedAt);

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
