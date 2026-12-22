using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaHareketAktarimi;
using FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using FurpaMerkezApi.Infrastructure.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.MuhasebeIslemleri;

public sealed class MuhasebeIzlemeMerkeziServiceTests
{
    private static MuhasebeIzlemeMerkeziService CreateService(bool configured = true)
    {
        var shopigoOptions = new DbContextOptionsBuilder<ShopigoCiroDbContext>()
            .UseInMemoryDatabase($"shopigo-test-{Guid.NewGuid():N}")
            .Options;
        var shopigo = new ShopigoCiroDbContext(shopigoOptions);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(configured ? new Dictionary<string, string?>
            {
                ["ConnectionStrings:MikroConnection"] = "Server=localhost;Database=MikroTest;",
                ["ConnectionStrings:FurpaConnection"] = "Server=localhost;Database=FurpaTest;",
                ["ConnectionStrings:AuthConnection"] = "Server=localhost;Database=AuthTest;"
            } : [])
            .Build();

        return new MuhasebeIzlemeMerkeziService(
            shopigo,
            null!,
            config,
            NullLogger<MuhasebeIzlemeMerkeziService>.Instance);
    }

    [Fact]
    public async Task GetDonemAnaliziAsync_RejectsRangesWithMoreThan31CalendarDays()
    {
        var service = CreateService();
        var end = DateTime.Today.AddDays(-1);
        var start = end.AddDays(-31);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetDonemAnaliziAsync(new MuhasebeIzlemeAralikRequest(start, end, null), CancellationToken.None));

        Assert.Contains("31", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetKdvMatrahMutabakatAsync_RejectsEndDateBeforeStartDate()
    {
        var service = CreateService();
        var start = DateTime.Today.AddDays(-2);
        var end = DateTime.Today.AddDays(-5);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetKdvMatrahMutabakatAsync(new MuhasebeIzlemeAralikRequest(start, end, null), CancellationToken.None));
    }

    [Fact]
    public async Task GetYevmiyeSaglikAsync_RejectsFutureDate()
    {
        var service = CreateService();
        var today = DateTime.Today;
        var tomorrow = today.AddDays(1);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetYevmiyeSaglikAsync(new MuhasebeIzlemeAralikRequest(today, tomorrow, null), CancellationToken.None));
    }

    [Fact]
    public async Task GetYevmiyeDetayAsync_RequiresSlipNoOrWarehouseAndZNo()
    {
        var service = CreateService();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetYevmiyeDetayAsync(new YevmiyeDetayRequest(DateTime.Today.AddDays(-1), null, 110, null), CancellationToken.None));
    }

    [Theory]
    [InlineData("116", "116", 116)]
    [InlineData("116", "101", 116)]
    [InlineData("", "101", 101)]
    [InlineData("invalid", "101", 101)]
    [InlineData("", "", 0)]
    public void ResolveWarehouseNo_PrefersValidMarketIdAndFallsBackToBranch(
        string marketId,
        string branchNo,
        int expected)
    {
        Assert.Equal(expected, MuhasebeIzlemeMerkeziService.ResolveWarehouseNo(marketId, branchNo));
    }

    [Theory]
    [InlineData("116", "101", true)]
    [InlineData("116", "116", false)]
    [InlineData("", "116", false)]
    [InlineData("invalid", "116", false)]
    public void HasWarehouseCodeConflict_RequiresTwoDifferentValidWarehouseNumbers(
        string marketId,
        string branchNo,
        bool expected)
    {
        Assert.Equal(expected, MuhasebeIzlemeMerkeziService.HasWarehouseCodeConflict(marketId, branchNo));
    }

    [Theory]
    [InlineData("111111", true, "OpenAccount", "ONL116")]
    [InlineData("111111", false, "Sale", "PSF116")]
    [InlineData("120.P001", true, "Sale", "PSF116")]
    public void ResolveSourceKind_ClassifiesOpenAccountOnlyWhenCustomerAndPaymentAgree(
        string customerCode,
        bool hasOpenAccountPayment,
        string expectedKind,
        string expectedSeries)
    {
        var kind = MuhasebeIzlemeMerkeziService.ResolveSourceKind(customerCode, hasOpenAccountPayment);

        Assert.Equal(expectedKind, kind);
        Assert.Equal(expectedSeries, MuhasebeIzlemeMerkeziService.BuildExpectedSeries(kind, 116));
        Assert.Equal("GPS116", MuhasebeIzlemeMerkeziService.BuildExpectedSeries("Refund", 116));
    }

    [Fact]
    public void MatchCashSummaries_UsesPaymentNumberAndKeepsWarehouseAndCash()
    {
        var rows = MuhasebeIzlemeMerkeziService.MatchCashSummaries(
            [new(116, 50, 2, 120m), new(118, 500, 1, 40m)],
            [new(50, "Sodexo", 2, "K.SOD"), new(7, "Unrelated", 1, "BANK")]);

        Assert.Equal("Sodexo", rows[0].PaymentName);
        Assert.Equal(2, rows[0].PaymentGenus);
        Assert.Equal(116, rows[0].WarehouseNo);
        Assert.Equal(120m, rows[0].Amount);
        Assert.Equal("Nakit", rows[1].PaymentName);
        Assert.Equal(118, rows[1].WarehouseNo);
    }

    [Fact]
    public void MatchCashSummaries_DoesNotSilentlyDropUnknownPayment()
    {
        Assert.Throws<InvalidOperationException>(() => MuhasebeIzlemeMerkeziService.MatchCashSummaries(
            [new(116, 999, 1, 10m)], []));
    }

    [Fact]
    public void MealMarketplaceRows_CountSharedAccountOnlyOnce()
    {
        var rows = MuhasebeIzlemeMerkeziService.BuildMealMarketplaceRows(
            [new(116, 50, "Sodexo POS", 2, "K.SOD", 2, 70m),
             new(116, 51, "Sodexo Kupon", 2, "K.SOD", 1, 30m)],
            new Dictionary<string, decimal> { ["K.SOD"] = 100m }, true);

        var row = Assert.Single(rows);
        Assert.Equal(100m, row.MikroCurrentAmount);
        Assert.Equal(100m, row.SummaryAmount);
        Assert.Equal(3, row.SummaryRowCount);
        Assert.Equal(0m, row.DifferenceAmount);
        Assert.Equal("Completed", row.Status);
        Assert.Contains("Kupon", row.PaymentName);
    }

    [Theory]
    [InlineData(false, "K.SOD", "SourceUnavailable")]
    [InlineData(true, "", "Warning")]
    public void MealMarketplaceRows_DoNotReportMissingSourcesOrMappingsAsSuccess(bool available, string code, string status)
    {
        var rows = MuhasebeIzlemeMerkeziService.BuildMealMarketplaceRows(
            [new(116, 50, "Sodexo", 2, code, 1, 0m)], new Dictionary<string, decimal>(), available);
        Assert.Equal(status, Assert.Single(rows).Status);
    }

    [Theory]
    [InlineData(0, 1000, 0, 500, 0, 500, 0, true, "Warning")]
    [InlineData(10, 1000, 100, 1000, 100, 1000, 100, true, "Completed")]
    [InlineData(10, 1000, 100, 1000, 100, 1000, 0, true, "Critical")]
    [InlineData(0, 0, 0, 0, 0, 0, 0, false, "SourceUnavailable")]
    [InlineData(0, 0, 0, 0, 0, 0, 0, true, "NotApplicable")]
    [InlineData(0, 0, 200, 0, 0, 0, 0, true, "Warning")]
    public void VatComparison_ChecksNetAmountsIncludingZeroRateAndSourceAvailability(
        int rate, int zNet, int zTax, int stockNet, int stockTax, int journalNet, int journalTax, bool available, string expected)
    {
        var result = MuhasebeIzlemeMerkeziService.EvaluateVatComparison(rate, zNet, zTax, stockNet, stockTax, journalNet, journalTax, available);
        Assert.Equal(expected, result.Status);
    }

    [Theory]
    [InlineData("OTHER-VKN", "", false)]
    [InlineData("VKN-A", "other-uuid", false)]
    [InlineData("VKN-A", "uuid-a", true)]
    [InlineData("VKN-A", "", true)]
    public void IncomingInvoiceMatch_RejectsConflictingVknAndUuid(string vkn, string uuid, bool matches)
    {
        var index = new MuhasebeIzlemeMerkeziService.MikroIncomingInvoiceIndex();
        index.Add("ABC26", 1, "ABC2026000000001", "uuid-a", "VKN-A", 100m, DateTime.Today);
        var invoice = new MuhasebeIzlemeMerkeziService.AuthInboxInvoiceRaw(
            "ABC2026000000001", uuid, DateTime.Today, "Test", vkn, 100m, true);
        Assert.Equal(matches, index.FindMatch(invoice) is not null);
    }

    [Fact]
    public void IncomingInvoiceMatch_AmbiguousUuidCannotFallBackToDocumentNumber()
    {
        var index = new MuhasebeIzlemeMerkeziService.MikroIncomingInvoiceIndex();
        index.Add("A", 1, "INV-A", "duplicate", "VKN-A", 100m, DateTime.Today);
        index.Add("B", 1, "INV-B", "duplicate", "VKN-A", 100m, DateTime.Today);
        Assert.Null(index.FindMatch(new("INV-A", "duplicate", DateTime.Today, "Test", "VKN-A", 100m, true)));
    }

    [Fact]
    public void IncomingInvoiceMatch_EqualAmountsInDifferentDocumentsAreStillAmbiguous()
    {
        var index = new MuhasebeIzlemeMerkeziService.MikroIncomingInvoiceIndex();
        index.Add("A", 1, "INV-A", "duplicate", "VKN-A", 100m, DateTime.Today);
        index.Add("B", 2, "INV-A", "duplicate", "VKN-A", 100m, DateTime.Today);
        Assert.Null(index.FindMatch(new("INV-A", "duplicate", DateTime.Today, "Test", "VKN-A", 100m, true)));
    }

    [Fact]
    public async Task MissingSources_DoNotProduceHealthyPeriodOrVatResults()
    {
        var service = CreateService(configured: false);
        var request = new MuhasebeIzlemeAralikRequest(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(-1), 116);
        var period = await service.GetDonemAnaliziAsync(request, CancellationToken.None);
        Assert.False(period.IsComplete);
        Assert.Equal(0, period.Summary.AverageHealthScore);
        Assert.All(period.CloseChecklist, c => Assert.Equal("SourceUnavailable", c.Status));
        var vat = await service.GetKdvMatrahMutabakatAsync(request, CancellationToken.None);
        Assert.False(vat.IsComplete);
        Assert.All(vat.RateComparisons, r => Assert.Equal("SourceUnavailable", r.Status));
        var collections = await service.GetTahsilatBankaMutabakatAsync(request, CancellationToken.None);
        Assert.False(collections.IsComplete);
        var invoices = await service.GetEBelgeButunlukAsync(request, CancellationToken.None);
        Assert.False(invoices.IsComplete);
        Assert.Equal(0, invoices.Summary.InboxMissingInMikroCount);
    }

    [Fact]
    public void CollectionQueries_UseBoundedGroupedAmountsAndScopedSignedCurrentMovements()
    {
        Assert.Contains("AS [RowCount]", AccountingMonitoringQueries.CashSummaries);
        Assert.Contains("GROUP BY s.BranchNo, s.PaymentTypeID", AccountingMonitoringQueries.CashSummaries);
        Assert.DoesNotContain("PaymentTypes", AccountingMonitoringQueries.CashSummaries);
        Assert.Contains("cha_srmrkkodu", AccountingMonitoringQueries.CurrentAccounts);
        Assert.Contains("@warehouseNo", AccountingMonitoringQueries.CurrentAccounts);
        Assert.Contains("c.cha_tip = 1", AccountingMonitoringQueries.CurrentAccounts);
        Assert.Contains("c.cha_iptal", AccountingMonitoringQueries.CurrentAccounts);
        Assert.Contains("OPENJSON(@accountCodes)", AccountingMonitoringQueries.CurrentAccounts);
    }
}
