namespace FurpaMerkezApi.Application.Common.Errors;

public sealed class UyumsoftPdfServiceException(string operationName, string technicalMessage)
    : Exception(ClientMessage, new InvalidOperationException(technicalMessage))
{
    public const string ClientMessage =
        "Uyumsoft PDF hizmetinde hata olustu. Belgenin PDF dosyasi su anda alinamiyor. " +
        "Bir sure sonra PDF goruntulemeyi tekrar deneyin; belgeyi yeniden gondermeyin.";

    public string OperationName { get; } = operationName;
}
