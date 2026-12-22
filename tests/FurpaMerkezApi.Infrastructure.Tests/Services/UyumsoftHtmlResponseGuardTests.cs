using FurpaMerkezApi.Infrastructure.Services;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Services;

public sealed class UyumsoftHtmlResponseGuardTests
{
    [Fact]
    public void Success_PreservesDocumentMarkupForIsolatedClientRendering()
    {
        const string html = "<html><head><style>table{width:100%}</style></head><body>Belge</body></html>";
        Assert.Equal(html, UyumsoftHtmlResponseGuard.Resolve(true, null, html, "View").HtmlContent);
    }

    [Theory]
    [InlineData(false, "<p>Belge</p>")]
    [InlineData(true, null)]
    [InlineData(true, " ")]
    public void Failure_IsAnUpstreamErrorNotAConflict(bool succeeded, string? html)
    {
        const string technical = "Server path C:\\private\\component.dll";
        var error = Assert.Throws<HttpRequestException>(() =>
            UyumsoftHtmlResponseGuard.Resolve(succeeded, technical, html, "View"));
        Assert.DoesNotContain(technical, error.Message);
        Assert.Equal(technical, error.InnerException!.Message);
    }

    [Fact]
    public void OversizedDocument_IsRejected() =>
        Assert.Throws<HttpRequestException>(() =>
            UyumsoftHtmlResponseGuard.Resolve(true, null, new string('x', 10_000_001), "View"));
}
