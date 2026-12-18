using System.ComponentModel.DataAnnotations;
using System.Globalization;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.WebApi.Controllers.Modules.StokIslemleri.SktRafKontrolu;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Modules.StokIslemleri.SktRafKontrolu;

public sealed class SktRafKontroluRequestValidationTests
{
    [Theory]
    [InlineData("tr-TR")]
    [InlineData("en-US")]
    public void DecimalQuantities_AreValidatedIndependentlyFromServerCulture(string cultureName)
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;

        try
        {
            var culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;

            var batch = new ExpiryShelfBatchHttpRequest
            {
                ExpiryDate = new DateOnly(2027, 1, 1),
                Quantity = 0.001m
            };
            var action = new ExpiryShelfActionHttpRequest
            {
                Type = ExpiryShelfActionType.Discounted,
                Quantity = 1.275m
            };

            Assert.Empty(Validate(batch));
            Assert.Empty(Validate(action));
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void ZeroQuantity_RemainsInvalid()
    {
        var request = new ExpiryShelfBatchHttpRequest
        {
            ExpiryDate = new DateOnly(2027, 1, 1),
            Quantity = 0m
        };

        Assert.NotEmpty(Validate(request));
    }

    private static IReadOnlyCollection<ValidationResult> Validate(object value)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(value, new ValidationContext(value), results, validateAllProperties: true);
        return results;
    }
}
