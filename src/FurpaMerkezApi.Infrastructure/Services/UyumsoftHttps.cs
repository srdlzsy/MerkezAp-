namespace FurpaMerkezApi.Infrastructure.Services;

internal static class UyumsoftHttps
{
    // Migrate only Uyumsoft's published production services, including persisted recovery URLs.
    internal static string Normalize(string? address)
    {
        var value = address?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsDefaultPort || uri.Host != "efatura.uyumsoft.com.tr" || uri.UserInfo.Length != 0 ||
            uri.Fragment.Length != 0 || (uri.Query.Length != 0 &&
                !uri.Query.Equals("?wsdl", StringComparison.OrdinalIgnoreCase)))
            return value;

        var service = uri.AbsolutePath.TrimEnd('/').ToLowerInvariant() switch
        {
            "/services/basicintegration" or "/services/integration" => "Integration",
            "/services/basicdespatchintegration" or "/services/despatchintegration" => "DespatchIntegration",
            _ => null
        };
        return service is null ? value : $"https://efatura.uyumsoft.com.tr/Services/{service}{uri.Query}";
    }

    internal static string RequireSecureAddress(string address)
    {
        if (!Uri.TryCreate(Normalize(address), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Uyumsoft bağlantısı için geçerli bir HTTPS servis adresi gerekiyor.");

        return uri.AbsoluteUri;
    }
}
