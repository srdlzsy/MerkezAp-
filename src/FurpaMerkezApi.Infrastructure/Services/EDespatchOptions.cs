namespace FurpaMerkezApi.Infrastructure.Services;

public sealed record EDespatchOptions(
    string EndpointUrl,
    string Username,
    string Password,
    string SupplierCustomerCode,
    string ProfileId,
    string DespatchAdviceTypeCode,
    string CountryCode,
    string CountryName,
    int TimeoutSeconds);

public sealed class EDespatchRuntimeOptions
{
    public const string SectionName = "EDespatchRuntime";

    public string SubmissionMode { get; set; } = EDespatchSubmissionModes.Durable;
}

public static class EDespatchSubmissionModes
{
    public const string Durable = "Durable";
    public const string Direct = "Direct";
}
