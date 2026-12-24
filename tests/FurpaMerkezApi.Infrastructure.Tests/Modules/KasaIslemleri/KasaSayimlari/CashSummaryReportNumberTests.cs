using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.KasaSayimlari.Commands;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.KasaSayimlari;

public sealed class CashSummaryReportNumberTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyRequest_KeepsNumericContract(bool isNew)
    {
        var result = CashSummaryReportNumber.Normalize(5275, null, isNew);
        Assert.Equal(5275, result.ZReportNo);
        Assert.Null(result.ReportNo);
        Assert.True(result.HasNumericIdentity);
    }

    [Theory]
    [InlineData(0, " X4XYT0Q9X004 ", "X4XYT0Q9X004", false)]
    [InlineData(42035874, "42035874", "42035874", true)]
    [InlineData(123, "000123", "000123", true)]
    [InlineData(0, "9999999999999999999", "9999999999999999999", false)]
    [InlineData(0, "Pav_2026/12.24-01", "Pav_2026/12.24-01", false)]
    public void Pav_PreservesCompleteReference(int zNo, string input, string expected, bool numeric)
    {
        var result = CashSummaryReportNumber.Normalize(zNo, input, true);
        Assert.Equal(zNo, result.ZReportNo);
        Assert.Equal(expected, result.ReportNo);
        Assert.Equal(numeric, result.HasNumericIdentity);
    }

    [Theory]
    [InlineData(0, "X4XYT0Q9X004", false)]
    [InlineData(123, "124", false)]
    [InlineData(123, "X4XYT0Q9X004", true)]
    [InlineData(123, "124", true)]
    [InlineData(0, "RAPOR 123", true)]
    [InlineData(0, "<script>", true)]
    [InlineData(-1, null, true)]
    public void InvalidOrMismatchedReference_IsRejected(int zNo, string? reportNo, bool isNew) =>
        Assert.Throws<ArgumentException>(() => CashSummaryReportNumber.Normalize(zNo, reportNo, isNew));

    [Fact]
    public void OverlengthReference_IsRejected() =>
        Assert.Throws<ArgumentException>(() => CashSummaryReportNumber.Normalize(0, new string('A', 41), true));

    [Fact]
    public void LegacyNumericReference_DoesNotRequireNewColumnValue()
    {
        var number = CashSummaryReportNumber.Normalize(123, "000123", false);
        Assert.Null(number.ReportNo);
        Assert.True(number.Matches(123, null));
    }

    [Fact]
    public void NumericIdentity_MatchesLegacyAndPaddedPav_ButNotAlphabeticZero()
    {
        var number = CashSummaryReportNumber.Normalize(123, "000123", true);
        Assert.True(number.Matches(123, null));
        Assert.True(number.Matches(123, "123"));
        Assert.False(number.Matches(124, null));
        Assert.False(number.Matches(null, null));
        Assert.False(CashSummaryReportNumber.Normalize(0, null, false).Matches(0, "ABC123"));
    }

    [Fact]
    public void AlphabeticIdentity_OnlyMatchesSameFullReference()
    {
        var number = CashSummaryReportNumber.Normalize(0, "X4XYT0Q9X004", true);
        Assert.True(number.Matches(0, "x4xyt0q9x004"));
        Assert.False(number.Matches(0, "X4XYT0Q9X005"));
        Assert.False(number.Matches(0, null));
        Assert.False(number.Matches(0, "9999999999999999999"));
    }
}
