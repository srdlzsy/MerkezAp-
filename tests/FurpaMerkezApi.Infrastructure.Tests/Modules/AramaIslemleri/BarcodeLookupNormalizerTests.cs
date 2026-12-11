using FurpaMerkezApi.Application.Modules.AramaIslemleri.Common;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AramaIslemleri;

public sealed class BarcodeLookupNormalizerTests
{
    [Fact]
    public void Normalize_ReturnsKilogramQuantity_For27ScaleBarcode()
    {
        var result = BarcodeLookupNormalizer.Normalize("2700174041103");

        Assert.Equal("2700174041103", result.OriginalBarcode);
        Assert.Equal("2700174", result.LookupBarcode);
        Assert.True(result.IsVariableWeightBarcode);
        Assert.Equal(4.11d, result.EmbeddedQuantity);
        Assert.Equal("KG", result.EmbeddedQuantityUnit);
        Assert.True(result.IsCheckDigitValid);
    }

    [Theory]
    [InlineData("2900284000018", 1d)]
    [InlineData("2900284000032", 3d)]
    [InlineData("2900282010002", 1d)]
    [InlineData("2900282020001", 2d)]
    [InlineData("2900282015007", 1.5d)]
    [InlineData("2900282150005", 15d)]
    [InlineData("2900740000002", 0d)]
    public void Normalize_ReturnsPieceQuantity_For29ScaleBarcode(string barcode, double expectedQuantity)
    {
        var result = BarcodeLookupNormalizer.Normalize(barcode);

        Assert.Equal(barcode, result.OriginalBarcode);
        Assert.Equal(barcode[..7], result.LookupBarcode);
        Assert.True(result.IsVariableWeightBarcode);
        Assert.Equal(expectedQuantity, result.EmbeddedQuantity);
        Assert.Equal("ADET", result.EmbeddedQuantityUnit);
        Assert.True(result.IsCheckDigitValid);
    }

    [Fact]
    public void GetLookupCandidates_AddsAlternate29Prefix_For27ScaleBarcode()
    {
        var result = BarcodeLookupNormalizer.Normalize("2700740000008");

        Assert.Equal(
            ["2700740", "2900740", "2700740000008"],
            BarcodeLookupNormalizer.GetLookupCandidates(result));
    }

    [Fact]
    public void GetLookupCandidates_AddsAlternate27Prefix_For29ScaleBarcode()
    {
        var result = BarcodeLookupNormalizer.Normalize("2900740000002");

        Assert.Equal(
            ["2900740", "2700740", "2900740000002"],
            BarcodeLookupNormalizer.GetLookupCandidates(result));
    }

    [Fact]
    public void ResolveMatchedQuantity_Converts27PayloadToPieces_WhenAlternate29BarcodeMatchesAdetProduct()
    {
        var lookup = BarcodeLookupNormalizer.Normalize("2700284000042");

        var result = BarcodeLookupNormalizer.ResolveMatchedQuantity(
            lookup,
            "2900284",
            "ADET");

        Assert.Equal(4d, result.EmbeddedQuantity);
        Assert.Equal("ADET", result.EmbeddedQuantityUnit);
    }

    [Theory]
    [InlineData("2700284", "ADET")]
    [InlineData("2900284", "KG")]
    [InlineData("2909999", "ADET")]
    public void ResolveMatchedQuantity_KeepsWeight_WhenPieceFallbackConditionsDoNotMatch(
        string matchedBarcode,
        string primaryUnitName)
    {
        var lookup = BarcodeLookupNormalizer.Normalize("2700284000042");

        var result = BarcodeLookupNormalizer.ResolveMatchedQuantity(
            lookup,
            matchedBarcode,
            primaryUnitName);

        Assert.Equal(0.004d, result.EmbeddedQuantity);
        Assert.Equal("KG", result.EmbeddedQuantityUnit);
    }

    [Fact]
    public void Normalize_KeepsBarcode_ForRegularBarcode()
    {
        var result = BarcodeLookupNormalizer.Normalize("8690000000000");

        Assert.Equal("8690000000000", result.OriginalBarcode);
        Assert.Equal("8690000000000", result.LookupBarcode);
        Assert.False(result.IsVariableWeightBarcode);
        Assert.Null(result.EmbeddedQuantity);
        Assert.Null(result.EmbeddedQuantityUnit);
    }

    [Theory]
    [InlineData("123456", true)]
    [InlineData("1234567", true)]
    [InlineData("12345", false)]
    [InlineData("ABC456", false)]
    public void IsPartialSuffixCandidate_RequiresAtLeastSixDigits(string value, bool expected)
    {
        Assert.Equal(expected, BarcodeLookupNormalizer.IsPartialSuffixCandidate(value));
    }
}
