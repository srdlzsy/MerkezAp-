using FurpaMerkezApi.Application.Modules.StokIslemleri.EtParcalama;
using FurpaMerkezApi.Application.Security;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.StokIslemleri.EtParcalama;

public sealed class MeatBreakdownTests
{
    [Fact]
    public void NrvAllocation_DistributesExactCarcassCostBySalesValueWithPennyReconciliation()
    {
        var inputs = new[]
        {
            new MeatBreakdownAllocationInputLine("016955", "DANA BONFILE KG", MeatBreakdownConstants.CategoryMainMeat, 5m, 1700m),
            new MeatBreakdownAllocationInputLine("015614", "DANA KUSBASI KG", MeatBreakdownConstants.CategoryMainMeat, 25m, 999.5m),
            new MeatBreakdownAllocationInputLine("015792", "DANA KOFTELIK KIYMA KG", MeatBreakdownConstants.CategoryMainMeat, 15m, 950m),
            new MeatBreakdownAllocationInputLine("015734", "DANA YEMEKLIK KIYMA KG", MeatBreakdownConstants.CategoryMainMeat, 45m, 750m),
            new MeatBreakdownAllocationInputLine("044143", "DANA KEMIK KG", MeatBreakdownConstants.CategoryByProduct, 4m, 15m)
        };

        var result = MeatBreakdownCostAllocator.Calculate(100m, 610m, inputs);

        Assert.Equal(MeatBreakdownConstants.AllocationMethodNrv, result.AllocationMethod);
        Assert.Equal(61_000m, result.SourceTotalCost);
        Assert.Equal(94m, result.TotalOutputKg);
        Assert.Equal(90m, result.MainMeatOutputKg);
        Assert.Equal(4m, result.ByProductOutputKg);
        Assert.Equal(6m, result.CuttingLossKg);
        Assert.Equal(94m, result.YieldPercent);
        Assert.Equal(90m, result.MainMeatYieldPercent);
        Assert.Equal(4m, result.ByProductYieldPercent);
        Assert.Equal(6m, result.CuttingLossPercent);

        // Exact penny-level reconciliation: sum of allocated line totals must equal source total cost.
        var sumAllocated = result.Lines.Sum(l => l.AllocatedTotalCost);
        Assert.Equal(result.SourceTotalCost, sumAllocated);

        // Higher-value cut (Bonfile) gets much higher unit cost than cheap by-product (Kemik).
        var bonfile = result.Lines.Single(l => l.OutputStockCode == "016955");
        var kemik = result.Lines.Single(l => l.OutputStockCode == "044143");
        Assert.True(bonfile.AllocatedUnitCost > 1_000m);
        Assert.True(kemik.AllocatedUnitCost < 20m);
    }

    [Fact]
    public void Allocation_WhenNoSalesPricesExist_FallsBackToWeightProportionWithExactSum()
    {
        var inputs = new[]
        {
            new MeatBreakdownAllocationInputLine("015614", "DANA KUSBASI KG", MeatBreakdownConstants.CategoryMainMeat, 30m, 0m),
            new MeatBreakdownAllocationInputLine("015734", "DANA YEMEKLIK KIYMA KG", MeatBreakdownConstants.CategoryMainMeat, 60m, 0m)
        };

        var result = MeatBreakdownCostAllocator.Calculate(100m, 610m, inputs);

        Assert.Equal(MeatBreakdownConstants.AllocationMethodWeightFallback, result.AllocationMethod);
        Assert.Equal(61_000m, result.Lines.Sum(l => l.AllocatedTotalCost));
        Assert.Equal(10m, result.CuttingLossKg);
    }

    [Fact]
    public void Allocation_RejectsOutputExceedingSourceCarcassWeight()
    {
        var inputs = new[]
        {
            new MeatBreakdownAllocationInputLine("015614", "DANA KUSBASI KG", MeatBreakdownConstants.CategoryMainMeat, 60m, 999.5m),
            new MeatBreakdownAllocationInputLine("015734", "DANA YEMEKLIK KIYMA KG", MeatBreakdownConstants.CategoryMainMeat, 45m, 750m)
        };

        var error = Assert.Throws<ArgumentException>(() =>
            MeatBreakdownCostAllocator.Calculate(100m, 610m, inputs));

        Assert.Contains("asamaz", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Allocation_DoesNotAssignNegativeCostWhenPenniesAreFewerThanOutputLines()
    {
        var lines = Enumerable.Range(0, 4).Select(i => new MeatBreakdownAllocationInputLine(
            $"CUT{i}", "Meat", MeatBreakdownConstants.CategoryMainMeat, 1m, 1m)).ToArray();
        var result = MeatBreakdownCostAllocator.Calculate(4m, 0.005m, lines);
        Assert.Equal(0.02m, result.SourceTotalCost);
        Assert.Equal(result.SourceTotalCost, result.Lines.Sum(line => line.AllocatedTotalCost));
        Assert.Equal(new[] { 0.01m, 0.01m, 0m, 0m }, result.Lines.Select(line => line.AllocatedTotalCost));
        Assert.All(result.Lines, line => Assert.True(line.AllocatedTotalCost >= 0m));
    }

    [Theory]
    [InlineData(0.01)]
    [InlineData(0.02)]
    [InlineData(100.01)]
    [InlineData(61000.01)]
    [InlineData(100000000000)]
    public void Allocation_PreservesExactSumAndNonNegativeShares(decimal total)
    {
        var lines = Enumerable.Range(1, 10).Select(i => new MeatBreakdownAllocationInputLine(
            $"CUT{i}", "Meat", MeatBreakdownConstants.CategoryMainMeat, i, i == 10 ? 0m : i * 1.13m)).ToArray();
        var result = MeatBreakdownCostAllocator.Calculate(100m, total / 100m, lines);
        Assert.Equal(result.SourceTotalCost, result.Lines.Sum(line => line.AllocatedTotalCost));
        Assert.All(result.Lines, line => Assert.InRange(line.AllocatedTotalCost, 0m, result.SourceTotalCost));
        Assert.Equal(0m, result.Lines.Last().AllocatedTotalCost);
    }

    [Fact]
    public void PermissionCatalog_ContainsAllSixEtParcalamaPermissions()
    {
        var expected = new[]
        {
            "stok-islemleri.et-parcalama.page",
            "stok-islemleri.et-parcalama.list",
            "stok-islemleri.et-parcalama.detail",
            "stok-islemleri.et-parcalama.create",
            "stok-islemleri.et-parcalama.update",
            "stok-islemleri.et-parcalama.all-warehouses"
        };

        foreach (var code in expected)
        {
            Assert.Contains(code, PermissionCatalog.Codes, StringComparer.OrdinalIgnoreCase);
        }
    }
}
