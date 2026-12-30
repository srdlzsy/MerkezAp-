namespace FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;

public sealed class DuplicateWarehouseOrderLineException(
    CreateIssuedWarehouseOrderRequest request, string stockCode, int firstLine, int repeatedLine)
    : ArgumentException(
        $"{stockCode} stok kodu {firstLine}. ve {repeatedLine}. satırlarda tekrar ediyor. " +
        "Miktarı kontrol edip ürünü tek satırda gönderin.", nameof(request.Lines))
{
    public Guid? ClientRequestId { get; } = request.ClientRequestId;
    public int InWarehouseNo { get; } = request.InWarehouseNo;
    public int OutWarehouseNo { get; } = request.OutWarehouseNo;
}
