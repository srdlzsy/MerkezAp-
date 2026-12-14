namespace FurpaMerkezApi.Domain.Entities;

public sealed class DocumentFlow
{
    private readonly List<DocumentFlowEvent> events = [];

    private DocumentFlow()
    {
        FlowKey = string.Empty;
        DocumentSerie = string.Empty;
    }

    public Guid Id { get; private set; }

    public string FlowKey { get; private set; }

    public DocumentFlowType DocumentType { get; private set; }

    public int SourceWarehouseNo { get; private set; }

    public int? TargetWarehouseNo { get; private set; }

    public string DocumentSerie { get; private set; }

    public int DocumentOrderNo { get; private set; }

    public string? DocumentNo { get; private set; }

    public string? ExternalDocumentNo { get; private set; }

    public string? ExternalUuid { get; private set; }

    public DocumentFlowStatus Status { get; private set; }

    public DocumentFlowStep CurrentStep { get; private set; }

    public string? LastError { get; private set; }

    public Guid? LastChangedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public IReadOnlyCollection<DocumentFlowEvent> Events => events;

    public DocumentFlow(
        Guid id,
        string flowKey,
        DocumentFlowType documentType,
        int sourceWarehouseNo,
        int? targetWarehouseNo,
        string documentSerie,
        int documentOrderNo,
        DateTime createdAtUtc)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Document flow id can not be empty.", nameof(id));
        }

        Id = id;
        FlowKey = NormalizeRequired(flowKey, nameof(flowKey), 180);
        DocumentType = documentType;
        SourceWarehouseNo = ValidateWarehouseNo(sourceWarehouseNo, nameof(sourceWarehouseNo));
        TargetWarehouseNo = targetWarehouseNo.HasValue
            ? ValidateWarehouseNo(targetWarehouseNo.Value, nameof(targetWarehouseNo))
            : null;
        DocumentSerie = NormalizeRequired(documentSerie, nameof(documentSerie), 20);
        DocumentOrderNo = documentOrderNo;
        Status = DocumentFlowStatus.Succeeded;
        CurrentStep = DocumentFlowStep.DocumentCreated;
        CreatedAtUtc = NormalizeUtc(createdAtUtc);
        UpdatedAtUtc = CreatedAtUtc;
    }

    public DocumentFlowEvent Record(
        DocumentFlowStep step,
        DocumentFlowStatus status,
        string message,
        string? error,
        Guid? changedByUserId,
        DateTime occurredAtUtc,
        string? documentNo = null,
        string? externalDocumentNo = null,
        string? externalUuid = null,
        int? targetWarehouseNo = null)
    {
        var occurredAt = NormalizeUtc(occurredAtUtc);

        if (targetWarehouseNo.HasValue)
        {
            TargetWarehouseNo = ValidateWarehouseNo(targetWarehouseNo.Value, nameof(targetWarehouseNo));
        }

        DocumentNo = NormalizeOptional(documentNo, 50) ?? DocumentNo;
        ExternalDocumentNo = NormalizeOptional(externalDocumentNo, 50) ?? ExternalDocumentNo;
        ExternalUuid = NormalizeOptional(externalUuid, 50) ?? ExternalUuid;
        Status = status;
        CurrentStep = step;
        LastError = status == DocumentFlowStatus.Failed
            ? NormalizeOptional(error, 2000) ?? NormalizeRequired(message, nameof(message), 500)
            : null;
        if (changedByUserId.HasValue && changedByUserId.Value != Guid.Empty)
        {
            LastChangedByUserId = changedByUserId;
        }
        UpdatedAtUtc = occurredAt;

        var flowEvent = new DocumentFlowEvent(
            Guid.NewGuid(),
            Id,
            step,
            status,
            message,
            error,
            changedByUserId,
            occurredAt);
        events.Add(flowEvent);

        return flowEvent;
    }

    public void ArchiveReplacedFlowKey(string archivedFlowKey)
    {
        FlowKey = NormalizeRequired(archivedFlowKey, nameof(archivedFlowKey), 180);
    }

    private static int ValidateWarehouseNo(int value, string parameterName)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(parameterName, "Warehouse no can not be negative.");
        }

        return value;
    }

    private static DateTime NormalizeUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime();

    private static string NormalizeRequired(string value, string parameterName, int maxLength)
    {
        var normalized = NormalizeOptional(value, maxLength);

        return normalized ?? throw new ArgumentException($"{parameterName} is required.", parameterName);
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim();
        return normalized.Length <= maxLength ? normalized : normalized[..maxLength];
    }
}

public enum DocumentFlowType
{
    CompanyShipment = 1,
    InterWarehouseShipment = 2,
    CompanyReturn = 3,
    WarehouseReturn = 4,
    CompanyReceiving = 5,
    IssuedCompanyOrder = 6,
    IssuedWarehouseOrder = 7,
    StockCard = 8,
    WarehouseCard = 9,
    CustomerCard = 10,
    StockSalesPrice = 11,
    StockMovementDocument = 12,
    CustomerMovementDocument = 13,
    CashSummary = 14,
    OutageReceipt = 15,
    ExpenseReceipt = 16,
    Virman = 17,
    InventoryCount = 18,
    ReceivedCompanyOrder = 19,
    ReceivedWarehouseOrder = 20,
    ScalesFileExport = 21,
    ProductFileExport = 22,
    CashierFileExport = 23,
    PromoFileExport = 24,
    CustomerFileExport = 25,
    AuthorizationFileUpdate = 26
}

public enum DocumentFlowStatus
{
    Succeeded = 1,
    Failed = 2
}

public enum DocumentFlowStep
{
    DocumentCreated = 1,
    EDespatchSubmission = 2,
    WarehouseReceivingAccepted = 3,
    OrderCreated = 4,
    DocumentUpdated = 5,
    DocumentDeleted = 6,
    MasterDataUpdated = 7,
    PriceUpdated = 8,
    PriceDeleted = 9,
    AxataOrderSent = 10,
    AxataDocumentImported = 11,
    OperationFileGenerated = 12
}
