using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

public sealed class AxataSynchronizationLiveTransportServiceTests
{
    [Fact]
    public void MatchesExistingOutboundOrder_ReturnsTrue_WhenHeaderAndLinesAreIdentical()
    {
        var payload = CreatePayload("3312384204", [(0, "018854", 10d)]);
        var headers = new[]
        {
            new AxataExistingOutboundOrderHeader("01    ", "3312384204   ", "3312384204")
        };
        var lines = new[]
        {
            new AxataExistingOutboundOrderLine("0   ", "018854   ", 10m, "01   ")
        };

        var result = AxataSynchronizationLiveTransportService.MatchesExistingOutboundOrder(
            payload,
            headers,
            lines);

        Assert.True(result);
    }

    [Fact]
    public void MatchesExistingOutboundOrder_ReturnsFalse_WhenDocumentBelongsToAnotherCustomer()
    {
        var payload = CreatePayload("3312384204", [(0, "018854", 10d)]);
        var headers = new[]
        {
            new AxataExistingOutboundOrderHeader("01", "4730004089", "4730004089")
        };
        var lines = new[]
        {
            new AxataExistingOutboundOrderLine("0", "018854", 10m, "01")
        };

        var result = AxataSynchronizationLiveTransportService.MatchesExistingOutboundOrder(
            payload,
            headers,
            lines);

        Assert.False(result);
    }

    [Fact]
    public void MatchesExistingOutboundOrder_ReturnsFalse_WhenAnyLineDiffers()
    {
        var payload = CreatePayload(
            "3312384204",
            [(0, "018854", 10d), (1, "000612", 2d)]);
        var headers = new[]
        {
            new AxataExistingOutboundOrderHeader("01", "3312384204", "3312384204")
        };
        var lines = new[]
        {
            new AxataExistingOutboundOrderLine("0", "018854", 10m, "01"),
            new AxataExistingOutboundOrderLine("1", "000612", 3m, "01")
        };

        var result = AxataSynchronizationLiveTransportService.MatchesExistingOutboundOrder(
            payload,
            headers,
            lines);

        Assert.False(result);
    }

    [Fact]
    public void MatchesExistingOutboundOrder_ReturnsTrue_WhenMatchingHeaderAndLinesShareDocumentNumberWithAnotherOrder()
    {
        var payload = CreatePayload("3312384204", [(0, "018854", 10d)]);
        var headers = new[]
        {
            new AxataExistingOutboundOrderHeader("01", "4730004089", "4730004089"),
            new AxataExistingOutboundOrderHeader("01", "3312384204", "3312384204")
        };
        var lines = new[]
        {
            new AxataExistingOutboundOrderLine("0", "010724", 52m, "01"),
            new AxataExistingOutboundOrderLine("0", "018854", 10m, "01")
        };

        var result = AxataSynchronizationLiveTransportService.MatchesExistingOutboundOrder(
            payload,
            headers,
            lines);

        Assert.True(result);
    }

    [Fact]
    public void MatchesExistingOutboundOrder_ReturnsFalse_WhenSingleHeaderHasAdditionalLines()
    {
        var payload = CreatePayload("3312384204", [(0, "018854", 10d)]);
        var headers = new[]
        {
            new AxataExistingOutboundOrderHeader("01", "3312384204", "3312384204")
        };
        var lines = new[]
        {
            new AxataExistingOutboundOrderLine("0", "018854", 10m, "01"),
            new AxataExistingOutboundOrderLine("1", "010724", 52m, "01")
        };

        var result = AxataSynchronizationLiveTransportService.MatchesExistingOutboundOrder(
            payload,
            headers,
            lines);

        Assert.False(result);
    }

    [Fact]
    public void EnsureNoOutboundOrderConflict_BlocksExistingDocumentWithDifferentCustomer()
    {
        var payload = CreatePayload("13255784342", [(0, "023956", 1440d)]);
        var presence = new AxataOutboundOrderPresence(
            HeaderExists: true,
            LineCount: 3,
            MatchesPayload: false,
            ExistingCustomerCode: "32003781");

        var exception = Assert.Throws<AxataOutboundOrderValidationException>(() =>
            AxataSynchronizationLiveTransportService.EnsureNoOutboundOrderConflict(payload, presence));

        Assert.Contains("AXATA yazimi durduruldu", exception.Message);
        Assert.Contains("32003781", exception.Message);
    }

    [Fact]
    public void EnsureNoOutboundOrderConflict_AllowsUnusedDocumentNumber()
    {
        var payload = CreatePayload("13255784342", [(0, "023956", 1440d)]);

        AxataSynchronizationLiveTransportService.EnsureNoOutboundOrderConflict(
            payload,
            new AxataOutboundOrderPresence(false, 0));
    }

    [Theory]
    [InlineData(330_000d)]
    [InlineData(15_000_000d)]
    public void ValidateInboundOrderPayload_AllowsHighVolumeBulkSupplies(double quantity)
    {
        var payload = CreateInboundPayload("F50.24234", "7001871", [(0, "090862", quantity)]);

        AxataSynchronizationLiveTransportService.ValidateInboundOrderPayload(payload);
    }

    [Fact]
    public void ValidateInboundOrderPayload_RejectsBarcodeSizedQuantity()
    {
        var payload = CreateInboundPayload("F50.24234", "7001871", [(0, "090862", 8_690_504_067_009d)]);

        var exception = Assert.Throws<AxataOutboundOrderValidationException>(() =>
            AxataSynchronizationLiveTransportService.ValidateInboundOrderPayload(payload));

        Assert.Contains("F50.24234", exception.Message);
        Assert.Contains("50000000", exception.Message);
    }

    [Fact]
    public void ValidateOutboundOrderPayload_AllowsHighVolumeBulkSuppliesAndRejectsBarcodeSizedQuantity()
    {
        var validPayload = CreatePayload("3312384204", [(0, "090862", 500_000d)]);
        AxataSynchronizationLiveTransportService.ValidateOutboundOrderPayload(validPayload);

        var invalidPayload = CreatePayload("3312384204", [(0, "090862", 8_690_504_067_009d)]);
        var exception = Assert.Throws<AxataOutboundOrderValidationException>(() =>
            AxataSynchronizationLiveTransportService.ValidateOutboundOrderPayload(invalidPayload));

        Assert.Contains("10000000", exception.Message);
    }

    [Fact]
    public void InboundOrder_RequiresCompleteMatchingHeaderAndLines()
    {
        var order = CreateInboundPayload("A.1", "F", [(0, "S1", 10), (1, "S2", 5)]);
        var first = new AxataExistingInboundOrderLine("0", "S1", "F", 10m);
        var last = new AxataExistingInboundOrderLine("1", "S2", "F", 5m);
        bool Matches(params AxataExistingInboundOrderLine[] lines) =>
            AxataSynchronizationLiveTransportService.MatchesExistingInboundOrder(order, ["F"], lines);

        Assert.True(Matches(last, first));
        Assert.False(Matches(first));
        Assert.False(Matches(first, first));
        Assert.False(Matches(first, last with { Quantity = 4m }));
        Assert.False(Matches(first, last with { StockCode = "S3" }));
        Assert.False(Matches(first, last with { Firm = "X" }));
        Assert.False(AxataSynchronizationLiveTransportService.MatchesExistingInboundOrder(order, ["X"], [first, last]));
    }

    private static AxataLegacyInboundOrderPayload CreateInboundPayload(
        string documentNumber,
        string supplierCode,
        IReadOnlyCollection<(int LineNo, string StockCode, double Quantity)> lines) =>
        new(
            documentNumber,
            "G01",
            new AxataLegacyInboundOrderMaster(
                "01",
                "G01",
                documentNumber,
                "01",
                supplierCode,
                "20261228",
                "20261228"),
            lines.Select(line => new AxataLegacyInboundOrderLine(
                    "01",
                    "G01",
                    documentNumber,
                    "01",
                    line.LineNo,
                    line.StockCode,
                    supplierCode,
                    line.Quantity,
                    "20261228",
                    "20261228"))
                .ToArray());

    private static AxataLegacyOutboundOrderPayload CreatePayload(
        string customerCode,
        IReadOnlyCollection<(int LineNo, string StockCode, double Quantity)> lines) =>
        new(
            "A.1979",
            "C02",
            new AxataLegacyOutboundOrderMaster(
                "01",
                "A.1979",
                "01",
                customerCode,
                customerCode,
                "01",
                "0",
                string.Empty,
                "C02",
                "C02"),
            lines.Select(line => new AxataLegacyOutboundOrderLine(
                    "01",
                    "A.1979",
                    line.LineNo,
                    line.StockCode,
                    line.Quantity,
                    "01"))
                .ToArray());
}
