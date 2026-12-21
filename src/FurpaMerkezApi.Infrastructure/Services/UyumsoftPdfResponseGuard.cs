using System.Text;
using FurpaMerkezApi.Application.Common.Errors;

namespace FurpaMerkezApi.Infrastructure.Services;

internal static class UyumsoftPdfResponseGuard
{
    internal static void ThrowIfConversionFailed(string? message, string operationName)
    {
        if (message is not null &&
            (message.Contains("could not start conversion", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("wnvhtmltopdf", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("wnvinternal", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UyumsoftPdfServiceException(operationName, message);
        }
    }

    internal static byte[] NormalizePdfData(byte[]? data, string operationName)
    {
        if (data is null || data.Length == 0)
        {
            throw new UyumsoftPdfServiceException(operationName, "Uyumsoft returned empty PDF data.");
        }

        if (HasPdfSignature(data)) return data;

        try
        {
            var decoded = Convert.FromBase64String(Encoding.ASCII.GetString(data).Trim());
            if (HasPdfSignature(decoded)) return decoded;
        }
        catch (FormatException)
        {
            // Some responses contain base64 text even though the WCF field is byte[].
        }

        throw new UyumsoftPdfServiceException(operationName, "Uyumsoft returned invalid PDF data.");
    }

    private static bool HasPdfSignature(ReadOnlySpan<byte> data) => data.StartsWith("%PDF-"u8);
}
