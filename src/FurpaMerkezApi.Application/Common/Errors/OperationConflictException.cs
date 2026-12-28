namespace FurpaMerkezApi.Application.Common.Errors;

public sealed class OperationConflictException(
    string errorCode,
    string message,
    bool retryable,
    Exception? innerException = null,
    Guid? relatedClientRequestId = null) : InvalidOperationException(message, innerException)
{
    public string ErrorCode { get; } = errorCode;

    public bool Retryable { get; } = retryable;

    public Guid? RelatedClientRequestId { get; } = relatedClientRequestId;
}

public static class OperationConflictErrorCodes
{
    public const string MikroWriteInProgress = "MIKRO_WRITE_IN_PROGRESS";
    public const string MikroWriteQueueBusy = "MIKRO_WRITE_QUEUE_BUSY";
    public const string MikroWriteOutcomeUnconfirmed = "MIKRO_WRITE_OUTCOME_UNCONFIRMED";
    public const string MikroDocumentIncomplete = "MIKRO_DOCUMENT_INCOMPLETE";
    public const string MikroDocumentContentMismatch = "MIKRO_DOCUMENT_CONTENT_MISMATCH";
    public const string CompanyReceivingSimilarReceipt = "COMPANY_RECEIVING_SIMILAR_RECEIPT";
    public const string MikroDocumentIdentityConflict = "MIKRO_DOCUMENT_IDENTITY_CONFLICT";
    public const string MikroDocumentChanged = "MIKRO_DOCUMENT_CHANGED";
    public const string MikroDocumentAmbiguous = "MIKRO_DOCUMENT_AMBIGUOUS";
    public const string MikroPosDocumentSequenceConflict = "MIKRO_POS_DOCUMENT_SEQUENCE_CONFLICT";
    public const string PosLegacyVatRateConflict = "POS_LEGACY_VAT_RATE_CONFLICT";
    public const string MikroOfficialDocumentAlreadyReceived = "MIKRO_OFFICIAL_DOCUMENT_ALREADY_RECEIVED";
    public const string WarehouseOrderLineClosed = "WAREHOUSE_ORDER_LINE_CLOSED";
    public const string GreenGrocerOverDeliveryConfirmationRequired = "GREEN_GROCER_OVER_DELIVERY_CONFIRMATION_REQUIRED";
    public const string GreenGrocerOverDeliveryCritical = "GREEN_GROCER_OVER_DELIVERY_CRITICAL";
    public const string WarehouseReceivingEDespatchRequired = "WAREHOUSE_RECEIVING_EDESPATCH_REQUIRED";
    public const string CreateReferenceNotFound = "CREATE_REFERENCE_NOT_FOUND";
    public const string MikroBusinessRuleRejected = "MIKRO_BUSINESS_RULE_REJECTED";
    public const string SafeWriteValidationRejected = "SAFE_WRITE_VALIDATION_REJECTED";
    public const string ClientRequestPayloadMismatch = "CLIENT_REQUEST_PAYLOAD_MISMATCH";
    public const string SafeWriteRetryAllowed = "SAFE_WRITE_RETRY_ALLOWED";
    public const string SafeWriteCancelled = "SAFE_WRITE_CANCELLED";
    public const string SafeWriteUnwrittenExpired = "SAFE_WRITE_UNWRITTEN_EXPIRED";
    public const string SafeWriteReviewChecking = "SAFE_WRITE_REVIEW_CHECKING";
    public const string TrendyolGoCatalogCreatePending = "TRENDYOL_GO_CATALOG_CREATE_PENDING";
    public const string ExpiryShelfBatchChanged = "EXPIRY_SHELF_BATCH_CHANGED";
}
