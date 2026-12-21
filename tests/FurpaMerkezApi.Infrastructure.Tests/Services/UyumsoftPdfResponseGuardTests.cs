using System.Text;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Infrastructure.Services;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Services;

public sealed class UyumsoftPdfResponseGuardTests
{
    [Theory]
    [InlineData("GetOutboxDespatchPdf")]
    [InlineData("GetInboxInvoicePdf")]
    [InlineData("GetOutboxInvoicePdf")]
    public void ConversionFailure_PreservesDiagnosticButExposesSafeMessage(string operation)
    {
        const string raw = "Could not start conversion. WinApi error code 5. Check 'wnvinternal.dat' near wnvhtmltopdf.dll";
        var error = Assert.Throws<UyumsoftPdfServiceException>(() =>
            UyumsoftPdfResponseGuard.ThrowIfConversionFailed(raw, operation));

        Assert.Equal(operation, error.OperationName);
        Assert.Equal(raw, error.InnerException!.Message);
        Assert.DoesNotContain("wnvinternal", error.Message);
        Assert.Contains("PDF", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Belge bulunamadi.")]
    [InlineData("Gecersiz kullanici adi veya sifre.")]
    [InlineData("Belge zaten mevcut.")]
    public void BusinessRejection_IsNotReclassifiedAsConversionFailure(string? message)
    {
        UyumsoftPdfResponseGuard.ThrowIfConversionFailed(message, "GetOutboxDespatchPdf");
    }

    [Fact]
    public void Normalize_AcceptsBinaryAndBase64Pdf()
    {
        var pdf = "%PDF-1.7\nexample"u8.ToArray();
        Assert.Same(pdf, UyumsoftPdfResponseGuard.NormalizePdfData(pdf, "GetInboxInvoicePdf"));
        Assert.Equal(pdf, UyumsoftPdfResponseGuard.NormalizePdfData(
            Encoding.ASCII.GetBytes(Convert.ToBase64String(pdf)), "GetOutboxDespatchPdf"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<html>server error</html>")]
    [InlineData("aW52YWxpZA==")]
    public void Normalize_RejectsEmptyOrNonPdfContent(string? content)
    {
        Assert.Throws<UyumsoftPdfServiceException>(() => UyumsoftPdfResponseGuard.NormalizePdfData(
            content is null ? null : Encoding.UTF8.GetBytes(content), "GetOutboxDespatchPdf"));
    }
}
