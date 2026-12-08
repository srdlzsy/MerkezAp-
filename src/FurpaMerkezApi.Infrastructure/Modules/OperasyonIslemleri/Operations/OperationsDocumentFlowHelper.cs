using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.Operations;
using FurpaMerkezApi.Domain.Entities;

namespace FurpaMerkezApi.Infrastructure.Modules.OperasyonIslemleri.Operations;

internal static class OperationsDocumentFlowHelper
{
    public static RecordDocumentFlowRequest CreateFileJobRecord(
        OperationFileKind kind,
        int warehouseNo,
        Guid jobId,
        Guid requestedByUserId,
        DocumentFlowStatus status,
        string message,
        IReadOnlyCollection<GeneratedOperationFileDto>? files = null,
        string? error = null)
    {
        var (docType, serie, defaultFileName) = MapKind(kind);
        var fileNames = files is { Count: > 0 }
            ? string.Join(", ", files.Select(file => file.FileName).Where(name => !string.IsNullOrWhiteSpace(name)))
            : defaultFileName;

        return new RecordDocumentFlowRequest(
            FlowKey: $"{docType}:{warehouseNo}:{jobId:N}",
            DocumentType: docType,
            SourceWarehouseNo: warehouseNo,
            TargetWarehouseNo: null,
            DocumentSerie: serie,
            DocumentOrderNo: 0,
            Step: DocumentFlowStep.OperationFileGenerated,
            Status: status,
            Message: message,
            Error: error,
            ChangedByUserId: requestedByUserId == Guid.Empty ? null : requestedByUserId,
            DocumentNo: Truncate(fileNames, 50),
            ExternalDocumentNo: null,
            ExternalUuid: jobId.ToString("D"));
    }

    public static RecordDocumentFlowRequest CreateAuthorizationFileUpdateRecord(
        int warehouseNo,
        Guid? changedByUserId,
        int updatedCount,
        IReadOnlyCollection<string> fileNames)
    {
        var flowId = Guid.NewGuid();
        var joinedNames = string.Join(", ", fileNames.Where(name => !string.IsNullOrWhiteSpace(name)));
        return new RecordDocumentFlowRequest(
            FlowKey: $"{DocumentFlowType.AuthorizationFileUpdate}:{warehouseNo}:{flowId:N}",
            DocumentType: DocumentFlowType.AuthorizationFileUpdate,
            SourceWarehouseNo: Math.Max(0, warehouseNo),
            TargetWarehouseNo: null,
            DocumentSerie: "YETKI",
            DocumentOrderNo: updatedCount,
            Step: DocumentFlowStep.MasterDataUpdated,
            Status: DocumentFlowStatus.Succeeded,
            Message: $"Yetki dosyalari guncellendi ({updatedCount} kayit): {joinedNames}",
            Error: null,
            ChangedByUserId: changedByUserId is { } id && id != Guid.Empty ? id : null,
            DocumentNo: Truncate(joinedNames, 50),
            ExternalDocumentNo: null,
            ExternalUuid: flowId.ToString("D"));
    }

    private static (DocumentFlowType DocumentType, string Serie, string DefaultFileName) MapKind(OperationFileKind kind) =>
        kind switch
        {
            OperationFileKind.ScalesFile => (DocumentFlowType.ScalesFileExport, "TERAZI", "ART_STM.txt"),
            OperationFileKind.ProductBarcodePluNoFile => (DocumentFlowType.ProductFileExport, "URUN", "URUN.DAT"),
            OperationFileKind.CashierFile => (DocumentFlowType.CashierFileExport, "KASIYER", "KASIYER.DAT, YETKI.DAT"),
            OperationFileKind.PromoFile => (DocumentFlowType.PromoFileExport, "PROMO", "PROMO.DAT"),
            OperationFileKind.CustomerFile => (DocumentFlowType.CustomerFileExport, "CARI", "EFATVNO.DAT"),
            _ => (DocumentFlowType.ProductFileExport, "OPERASYON", kind.ToString())
        };

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
