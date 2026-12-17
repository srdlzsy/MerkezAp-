using FurpaMerkezApi.WebApi.Errors;
using FurpaMerkezApi.Application.Common.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Middleware;

public sealed class ClientErrorMessageResolverTests
{
    [Fact]
    public void ResolveException_ReturnsCompanyReceivingRouteDetailWithoutMasking()
    {
        var exception = new CompanyReceivingWarehouseRouteException(
            116,
            [new CompanyReceivingWarehouseRouteViolation("000219", "PALET", "01", "Depo 50 MERKEZ DEPO")]);

        var resolved = ClientErrorMessageResolver.ResolveException(exception);

        Assert.Equal(StatusCodes.Status400BadRequest, resolved.StatusCode);
        Assert.Equal(ClientErrorCodes.CompanyReceivingWarehouseRouteError, resolved.ErrorCode);
        Assert.Contains("000219", resolved.Detail);
        Assert.Contains("Depo 50 MERKEZ DEPO", resolved.Detail);
    }

    [Theory]
    [InlineData("Lines[1].Quantity", "Satır 2 - Miktar")]
    [InlineData("$.lines[0].stockCode", "Satır 1 - Stok Kodu")]
    [InlineData("Lines[2].UnitPointer", "Satır 3 - Birim")]
    [InlineData("SourceWarehouseNo", "Kaynak Depo")]
    [InlineData("DocumentDate", "Belge Tarihi")]
    [InlineData("$", "İstek")]
    public void FormatFieldPath_HumanizesNestedAndIndexedPaths(string field, string expected)
    {
        Assert.Equal(expected, ClientErrorMessageResolver.FormatFieldPath(field));
    }

    [Fact]
    public void ApplyValidationProblemDetails_LocalizesAllErrorsAndBuildsSummaryWithOverflowCount()
    {
        var problemDetails = new ValidationProblemDetails(new Dictionary<string, string[]>
        {
            ["Lines[1].Quantity"] = ["The field Quantity must be between 1 and 2147483647."],
            ["Lines[0].StockCode"] = ["The StockCode field is required."],
            ["DocumentNo"] = ["The field DocumentNo must be a string with a maximum length of 50."],
            ["Email"] = ["The Email field is not a valid e-mail address."],
            ["TargetWarehouseNo"] = ["The JSON value could not be converted to System.Int32."],
            ["Password"] = ["The field Password must be a string with a minimum length of 6 and a maximum length of 200."]
        });

        ClientErrorMessageResolver.ApplyValidationProblemDetails(
            problemDetails,
            "/api/sevk-islemleri/depolar-arasi-sevkler",
            "corr-123");

        Assert.Equal(StatusCodes.Status400BadRequest, problemDetails.Status);
        Assert.Equal("Gecersiz istek", problemDetails.Title);
        Assert.Equal(ClientErrorCodes.ValidationError, problemDetails.Extensions["errorCode"]);
        Assert.Equal("corr-123", problemDetails.Extensions["correlationId"]);

        Assert.Equal(["Satır 2 - Miktar sıfırdan büyük olmalıdır."], problemDetails.Errors["Lines[1].Quantity"]);
        Assert.Equal(["Satır 1 - Stok Kodu alanı zorunludur."], problemDetails.Errors["Lines[0].StockCode"]);
        Assert.Equal(["Belge No en fazla 50 karakter olmalıdır."], problemDetails.Errors["DocumentNo"]);
        Assert.Equal(["E-posta geçerli bir e-posta adresi olmalıdır."], problemDetails.Errors["Email"]);
        Assert.Equal(["Hedef Depo alanı beklenen biçimde değil."], problemDetails.Errors["TargetWarehouseNo"]);
        Assert.Equal(["Şifre en az 6, en fazla 200 karakter olmalıdır."], problemDetails.Errors["Password"]);

        // Summary includes first 4 errors and "+2 hata" for the remaining 2.
        Assert.Contains("Satır 2 - Miktar sıfırdan büyük olmalıdır.", problemDetails.Detail);
        Assert.Contains("(+2 hata)", problemDetails.Detail);

        // Old APK compatibility: no English marker may survive in detail or errors.
        Assert.False(ClientErrorMessageResolver.ContainsOldClientBlockedEnglishMarker(problemDetails.Detail));
        foreach (var message in problemDetails.Errors.Values.SelectMany(x => x))
        {
            Assert.False(ClientErrorMessageResolver.ContainsOldClientBlockedEnglishMarker(message));
        }
    }

    [Fact]
    public void ResolveException_TranslatesKnownBusinessErrorsAndAssignsErrorCodes()
    {
        var conflict = ClientErrorMessageResolver.ResolveException(
            new InvalidOperationException("This e-despatch is already being processed. Refresh its status; do not submit again."));
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal(ClientErrorCodes.EDespatchInProgress, conflict.ErrorCode);
        Assert.Contains("e-irsaliye", conflict.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.False(ClientErrorMessageResolver.ContainsOldClientBlockedEnglishMarker(conflict.Detail));

        var notFound = ClientErrorMessageResolver.ResolveException(
            new KeyNotFoundException("Company order line was not found: 1234"));
        Assert.Equal(StatusCodes.Status404NotFound, notFound.StatusCode);
        Assert.Equal(ClientErrorCodes.ResourceNotFound, notFound.ErrorCode);
        Assert.Equal("Bağlı firma sipariş satırı bulunamadı.", notFound.Detail);
    }

    [Theory]
    [InlineData("Warehouse no must be greater than zero.", "Depo No sıfırdan büyük olmalıdır.", ClientErrorCodes.ValidationRange)]
    [InlineData("Document key is invalid.", "Evrak anahtarı geçersizdir.", ClientErrorCodes.ValidationFormat)]
    [InlineData("User id can not be empty.", "Kullanıcı kimliği alanı zorunludur.", ClientErrorCodes.ValidationRequired)]
    [InlineData("Average window days must be between 1 and 365.", "Ortalama hesaplama gün aralığı 1 ile 365 arasında olmalıdır.", ClientErrorCodes.ValidationRange)]
    [InlineData("New password must be at least 6 characters.", "Yeni şifre en az 6 karakter olmalıdır.", ClientErrorCodes.ValidationRange)]
    [InlineData("TCKN must be 11 digits.", "TCKN 11 haneli olmalıdır.", ClientErrorCodes.ValidationFormat)]
    [InlineData("Start date can not be later than end date.", "Başlangıç tarihi bitiş tarihinden sonra olamaz.", ClientErrorCodes.ValidationDateRange)]
    public void ResolveException_TranslatesCommonArgumentValidationPatterns(
        string raw,
        string expectedDetail,
        string expectedErrorCode)
    {
        var resolved = ClientErrorMessageResolver.ResolveException(new ArgumentException(raw));

        Assert.Equal(StatusCodes.Status400BadRequest, resolved.StatusCode);
        Assert.Equal(expectedDetail, resolved.Detail);
        Assert.Equal(expectedErrorCode, resolved.ErrorCode);
        Assert.False(ClientErrorMessageResolver.ContainsOldClientBlockedEnglishMarker(resolved.Detail));
    }

    [Theory]
    [InlineData(@"C:\Users\admin\secret.txt")]
    [InlineData(@"\\10.0.0.55\kasa\144\HR091126.160")]
    [InlineData("Violation of UNIQUE KEY constraint 'UQ_Users'. Cannot insert duplicate key.")]
    [InlineData("The configured execution strategy does not support user-initiated transactions.")]
    [InlineData("Object reference not set to an instance of an object. at Foo.cs:line 42")]
    public void ResolveException_MasksSensitiveAndTechnicalErrors(string sensitiveMessage)
    {
        var resolved = ClientErrorMessageResolver.ResolveException(new InvalidOperationException(sensitiveMessage));

        Assert.Equal(StatusCodes.Status409Conflict, resolved.StatusCode);
        Assert.Equal(ClientErrorCodes.OperationConflict, resolved.ErrorCode);
        Assert.Equal(ClientErrorMessageResolver.GetFallbackDetail(StatusCodes.Status409Conflict), resolved.Detail);
        Assert.DoesNotContain("10.0.0.55", resolved.Detail);
        Assert.DoesNotContain("secret.txt", resolved.Detail);
        Assert.DoesNotContain("duplicate key", resolved.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolveException_NeverExposes500ExceptionMessage()
    {
        var resolved = ClientErrorMessageResolver.ResolveException(
            new NullReferenceException("Internal secret state blew up"));

        Assert.Equal(StatusCodes.Status500InternalServerError, resolved.StatusCode);
        Assert.Equal(ClientErrorCodes.InternalServerError, resolved.ErrorCode);
        Assert.DoesNotContain("Internal secret state", resolved.Detail);
    }

    [Fact]
    public void ResolveException_TranslatesUyumsoft10003DeadlockToClearTurkishMessage()
    {
        var resolved = ClientErrorMessageResolver.ResolveException(
            new InvalidOperationException(
                "10003: İrsaliye veritabanına kaydedilemedi. Hata: Transaction (Process ID 790) was deadlocked on lock resources with another process. Rerun the transaction."));

        Assert.Equal(StatusCodes.Status409Conflict, resolved.StatusCode);
        Assert.Equal(ClientErrorCodes.OperationConflict, resolved.ErrorCode);
        Assert.Contains("Uyumsoft sunucusunda", resolved.Detail);
        Assert.DoesNotContain("Process ID 790", resolved.Detail);
    }
}
