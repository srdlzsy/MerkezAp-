using FurpaMerkezApi.Application.Modules.KasaIslemleri.BanknotTakipleri;
using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.BanknotTakipleri;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.BanknotTakipleri;

public sealed class BanknoteTrackQueryExecutorTests
{
    [Fact]
    public void NormalizeDateRange_WithoutEndDate_ReturnsSingleDayWindow()
    {
        var (start, next) = BanknoteTrackQueryExecutor.NormalizeDateRange(
            new DateTime(2026, 12, 3, 14, 30, 0));

        Assert.Equal(new DateTime(2026, 12, 3), start);
        Assert.Equal(new DateTime(2026, 12, 4), next);
    }

    [Fact]
    public void NormalizeDateRange_WithEndDate_ReturnsInclusiveDateWindow()
    {
        var (start, next) = BanknoteTrackQueryExecutor.NormalizeDateRange(
            new DateTime(2026, 12, 1, 9, 15, 0),
            new DateTime(2026, 12, 3, 21, 45, 0));

        Assert.Equal(new DateTime(2026, 12, 1), start);
        Assert.Equal(new DateTime(2026, 12, 4), next);
    }

    [Fact]
    public void NormalizeDateRange_ThrowsWhenEndDateBeforeStartDate()
    {
        Assert.Throws<ArgumentException>(() =>
            BanknoteTrackQueryExecutor.NormalizeDateRange(
                new DateTime(2026, 12, 5),
                new DateTime(2026, 12, 3)));
    }

    [Fact]
    public void NormalizeDateRange_ThrowsWhenRangeExceeds366Days()
    {
        Assert.Throws<ArgumentException>(() =>
            BanknoteTrackQueryExecutor.NormalizeDateRange(
                new DateTime(2025, 1, 1),
                new DateTime(2026, 1, 2)));
    }

    [Fact]
    public void NormalizeDateRange_AllowsExactly366InclusiveDays()
    {
        var (start, next) = BanknoteTrackQueryExecutor.NormalizeDateRange(
            new DateTime(2025, 1, 1),
            new DateTime(2026, 1, 1));

        Assert.Equal(new DateTime(2025, 1, 1), start);
        Assert.Equal(new DateTime(2026, 1, 2), next);
    }

    [Fact]
    public void Validate_AllowsValidDateRangeAndOptionalEndDate()
    {
        BanknoteTrackQueryExecutor.Validate(
            new BanknoteTrackListRequest(
                new DateTime(2026, 12, 1),
                WarehouseNo: 110,
                Search: null,
                EndDate: new DateTime(2026, 12, 3)));
    }
}
