using FurpaMerkezApi.Application.Abstractions.Services;

namespace FurpaMerkezApi.Infrastructure.Services;

internal static class UyumsoftHtmlResponseGuard
{
    internal static DocumentHtmlResponse Resolve(bool succeeded, string? message, string? html, string operation)
    {
        if (!succeeded || string.IsNullOrWhiteSpace(html) || html.Length > 10_000_000)
            throw new HttpRequestException($"Uyumsoft HTML view unavailable. Operation={operation}",
                new InvalidOperationException(message ?? "Empty or oversized HTML response."));

        // Returned as JSON, never as active HTML on the API origin.
        return new DocumentHtmlResponse(html);
    }
}
