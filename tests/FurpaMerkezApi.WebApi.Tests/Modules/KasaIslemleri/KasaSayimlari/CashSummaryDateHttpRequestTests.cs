using System.ComponentModel.DataAnnotations;
using FurpaMerkezApi.WebApi.Controllers.Modules.KasaIslemleri.KasaSayimlari;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.KasaIslemleri.KasaSayimlari;

public sealed class CashSummaryDateHttpRequestTests
{
    [Fact]
    public void Validate_RejectsDateBeforeSqlDateTimeMinimum()
    {
        var request = new CashSummaryDateHttpRequest
        {
            DateToGet = new DateTime(26, 12, 3)
        };
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(
            request,
            new ValidationContext(request),
            results,
            validateAllProperties: true);

        Assert.False(isValid);
        Assert.Contains(results, result =>
            result.MemberNames.Contains(nameof(CashSummaryDateHttpRequest.DateToGet)));
    }

    [Fact]
    public void Validate_AcceptsSqlDateTimeMinimum()
    {
        var request = new CashSummaryDateHttpRequest
        {
            DateToGet = new DateTime(1753, 1, 1)
        };
        var results = new List<ValidationResult>();

        var isValid = Validator.TryValidateObject(
            request,
            new ValidationContext(request),
            results,
            validateAllProperties: true);

        Assert.True(isValid);
        Assert.Empty(results);
    }
}
