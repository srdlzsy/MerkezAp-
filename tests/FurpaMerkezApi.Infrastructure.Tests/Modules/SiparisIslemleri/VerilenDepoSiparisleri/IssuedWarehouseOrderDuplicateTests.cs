using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.SiparisIslemleri.VerilenDepoSiparisleri;

public sealed class IssuedWarehouseOrderDuplicateTests
{
    [Fact]
    public void RepeatedStock_RejectsNewWriteWithoutChangingAmounts()
    {
        CreateIssuedWarehouseOrderLineRequest[] lines =
        [
            new(" 031720 ", 24), new("other", 1),
            new("031720", 12, RecommendedQuantity: 0, Description: " ", PackageCode: "")
        ];
        var request = new CreateIssuedWarehouseOrderRequest(143, 50, null, null, null, lines,
            ClientRequestId: Guid.NewGuid(), ForceCreateNew: true);
        var error = Assert.Throws<DuplicateWarehouseOrderLineException>(
            () => CreateIssuedWarehouseOrderUseCase.EnsureDistinctLines(request));

        Assert.Contains("031720", error.Message);
        Assert.Contains("1. ve 3.", error.Message);
        Assert.Equal(request.ClientRequestId, error.ClientRequestId);
        Assert.Equal(new double[] { 24, 1, 12 }, lines.Select(x => x.Quantity));
    }

    [Fact]
    public void DistinctBusinessFields_AreNotCollapsed()
    {
        var line = new CreateIssuedWarehouseOrderLineRequest("031720", 24);
        CreateIssuedWarehouseOrderUseCase.EnsureDistinctLines(new(143, 50, null, null, null,
            [line, line with { StockCode = "31720" }, line with { UnitPrice = 1 },
             line with { Description = "kampanya" }, line with { PackageCode = "P" },
             line with { ProjectCode = "A" }, line with { ResponsibilityCenter = "B" }]));
    }
}
