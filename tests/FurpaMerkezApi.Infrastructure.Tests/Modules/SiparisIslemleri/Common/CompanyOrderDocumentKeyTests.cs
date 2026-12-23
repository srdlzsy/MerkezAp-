using System.Text;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.Common;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.SiparisIslemleri.Common;

public sealed class CompanyOrderDocumentKeyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void UnsupportedSerie_DoesNotCreateDocumentKey(string? serie)
    {
        Assert.False(CompanyOrderDocumentKey.IsSupportedSerie(serie));
        Assert.Null(CompanyOrderDocumentKey.CreateOrNull(50, serie, 974));
        Assert.Throws<ArgumentException>(() => CompanyOrderDocumentKey.Create(50, serie!, 974));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_RejectsManuallyEncodedKeyWithUnsupportedSerie(string serie)
    {
        var key = Convert.ToBase64String(Encoding.UTF8.GetBytes($"50|{serie}|974"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        Assert.Throws<ArgumentException>(() => CompanyOrderDocumentKey.Parse(key));
    }

    [Theory]
    [InlineData("F50", "F50")]
    [InlineData(" F50 ", "F50")]
    [InlineData("F.50", "F.50")]
    public void SupportedSerie_RoundTripsWithoutChangingDocumentNumber(string serie, string expectedSerie)
    {
        var key = CompanyOrderDocumentKey.Create(50, serie, 974);
        var request = CompanyOrderDocumentKey.Parse(key);

        Assert.True(CompanyOrderDocumentKey.IsSupportedSerie(serie));
        Assert.Equal(50, request.WarehouseNo);
        Assert.Equal(expectedSerie, request.DocumentSerie);
        Assert.Equal(974, request.DocumentOrderNo);
    }
}
