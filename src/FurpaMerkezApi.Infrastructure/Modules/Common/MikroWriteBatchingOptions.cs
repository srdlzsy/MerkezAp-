namespace FurpaMerkezApi.Infrastructure.Modules.Common;

public sealed class MikroWriteBatchingOptions
{
    public const string SectionName = "MikroWriteBatching";

    public bool InterWarehouseShipmentEnabled { get; init; }

    public bool MovementExtraBulkEnabled { get; init; }
    public int MovementExtraBulkThreshold { get; init; } = 30;

    public bool WarehouseReturnEnabled { get; init; }

    public bool CompanyReceivingEnabled { get; init; }

    public bool CompanyReturnEnabled { get; init; }

    public bool StockReceiptEnabled { get; init; }

    public bool VirmanEnabled { get; init; }

    public bool AxataEnabled { get; init; }

    public bool GreenGrocerReceivingEnabled { get; init; }

    public bool StockMovementWriteCoordinationEnabled { get; init; }

    public int StockMovementWriteCoordinationTimeoutSeconds { get; init; } = 120;

    // Zero keeps the normal EF timeout for all attempts.
    public int ReceivingFirstWriteTimeoutSeconds { get; init; } = 8;

    public int BulkCopyTimeoutSeconds { get; init; } = 300;

    public int LockWaitTimeoutSeconds { get; init; } = 30;
}
