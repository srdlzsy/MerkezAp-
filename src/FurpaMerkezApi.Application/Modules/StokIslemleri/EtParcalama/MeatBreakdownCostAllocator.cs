namespace FurpaMerkezApi.Application.Modules.StokIslemleri.EtParcalama;

public sealed record MeatBreakdownAllocationInputLine(
    string OutputStockCode,
    string OutputStockName,
    string LineCategory,
    decimal QuantityKg,
    decimal SalesUnitPrice);

public sealed record MeatBreakdownAllocationResult(
    decimal SourceQuantityKg,
    decimal SourceUnitCost,
    decimal SourceTotalCost,
    string AllocationMethod,
    decimal TotalOutputKg,
    decimal MainMeatOutputKg,
    decimal ByProductOutputKg,
    decimal CuttingLossKg,
    decimal YieldPercent,
    decimal MainMeatYieldPercent,
    decimal ByProductYieldPercent,
    decimal CuttingLossPercent,
    decimal TotalSalesValue,
    decimal EstimatedGrossProfit,
    decimal EstimatedGrossMarginPercent,
    IReadOnlyCollection<MeatBreakdownPreviewLineDto> Lines);

public static class MeatBreakdownCostAllocator
{
    public static MeatBreakdownAllocationResult Calculate(
        decimal sourceQuantityKg,
        decimal sourceUnitCost,
        IReadOnlyList<MeatBreakdownAllocationInputLine> outputLines)
    {
        if (sourceQuantityKg <= 0m)
        {
            throw new ArgumentException("Parcalanan karkas miktari sifirdan buyuk olmalidir.", nameof(sourceQuantityKg));
        }

        if (sourceUnitCost < 0m)
        {
            throw new ArgumentException("Kaynak karkas birim maliyeti negatif olamaz.", nameof(sourceUnitCost));
        }

        if (outputLines is null || outputLines.Count == 0)
        {
            throw new ArgumentException("En az bir cikti urun satiri girilmelidir.", nameof(outputLines));
        }

        foreach (var line in outputLines)
        {
            if (string.IsNullOrWhiteSpace(line.OutputStockCode))
            {
                throw new ArgumentException("Cikti urun stok kodu bos olamaz.", nameof(outputLines));
            }

            if (line.QuantityKg <= 0m)
            {
                throw new ArgumentException($"'{line.OutputStockCode}' icin miktar sifirdan buyuk olmalidir.", nameof(outputLines));
            }

            if (line.SalesUnitPrice < 0m)
            {
                throw new ArgumentException($"'{line.OutputStockCode}' icin satis fiyati negatif olamaz.", nameof(outputLines));
            }
        }

        var normalizedSourceQty = Math.Round(sourceQuantityKg, 3, MidpointRounding.AwayFromZero);
        var normalizedUnitCost = Math.Round(sourceUnitCost, 4, MidpointRounding.AwayFromZero);
        var sourceTotalCost = Math.Round(normalizedSourceQty * normalizedUnitCost, 2, MidpointRounding.AwayFromZero);

        var quantities = outputLines.Select(x => Math.Round(x.QuantityKg, 3, MidpointRounding.AwayFromZero)).ToArray();
        var totalOutputKg = quantities.Sum();

        if (totalOutputKg > normalizedSourceQty + 0.001m)
        {
            throw new ArgumentException(
                $"Toplam cikti miktari ({totalOutputKg:0.###} kg), parcalanan karkas miktarini ({normalizedSourceQty:0.###} kg) asamaz.");
        }

        var cuttingLossKg = Math.Max(0m, Math.Round(normalizedSourceQty - totalOutputKg, 3, MidpointRounding.AwayFromZero));
        var mainMeatOutputKg = 0m;
        var byProductOutputKg = 0m;
        var salesValues = new decimal[outputLines.Count];

        for (var i = 0; i < outputLines.Count; i++)
        {
            var category = MeatBreakdownConstants.NormalizeCategory(outputLines[i].LineCategory);
            if (category == MeatBreakdownConstants.CategoryByProduct)
            {
                byProductOutputKg += quantities[i];
            }
            else
            {
                mainMeatOutputKg += quantities[i];
            }

            salesValues[i] = Math.Round(quantities[i] * outputLines[i].SalesUnitPrice, 2, MidpointRounding.AwayFromZero);
        }

        var totalSalesValue = salesValues.Sum();
        var allocatedTotals = new decimal[outputLines.Count];
        string allocationMethod;

        if (sourceTotalCost == 0m)
        {
            allocationMethod = MeatBreakdownConstants.AllocationMethodZeroCost;
        }
        else if (totalSalesValue > 0m)
        {
            allocationMethod = MeatBreakdownConstants.AllocationMethodNrv;
            DistributeWithExactSum(sourceTotalCost, salesValues, allocatedTotals);
        }
        else
        {
            allocationMethod = MeatBreakdownConstants.AllocationMethodWeightFallback;
            DistributeWithExactSum(sourceTotalCost, quantities, allocatedTotals);
        }

        var resultLines = new List<MeatBreakdownPreviewLineDto>(outputLines.Count);
        for (var i = 0; i < outputLines.Count; i++)
        {
            var line = outputLines[i];
            var qty = quantities[i];
            var allocatedTotal = allocatedTotals[i];
            var allocatedUnitCost = qty > 0m
                ? Math.Round(allocatedTotal / qty, 4, MidpointRounding.AwayFromZero)
                : 0m;
            var ratioPercent = Math.Round((qty / normalizedSourceQty) * 100m, 2, MidpointRounding.AwayFromZero);
            var costSharePercent = sourceTotalCost > 0m
                ? Math.Round((allocatedTotal / sourceTotalCost) * 100m, 2, MidpointRounding.AwayFromZero)
                : 0m;

            resultLines.Add(new MeatBreakdownPreviewLineDto(
                line.OutputStockCode.Trim().ToUpperInvariant(),
                string.IsNullOrWhiteSpace(line.OutputStockName) ? line.OutputStockCode.Trim().ToUpperInvariant() : line.OutputStockName.Trim(),
                MeatBreakdownConstants.NormalizeCategory(line.LineCategory),
                qty,
                ratioPercent,
                Math.Round(line.SalesUnitPrice, 4, MidpointRounding.AwayFromZero),
                salesValues[i],
                costSharePercent,
                allocatedUnitCost,
                allocatedTotal));
        }

        var yieldPercent = Math.Round((totalOutputKg / normalizedSourceQty) * 100m, 2, MidpointRounding.AwayFromZero);
        var mainMeatYieldPercent = Math.Round((mainMeatOutputKg / normalizedSourceQty) * 100m, 2, MidpointRounding.AwayFromZero);
        var byProductYieldPercent = Math.Round((byProductOutputKg / normalizedSourceQty) * 100m, 2, MidpointRounding.AwayFromZero);
        var cuttingLossPercent = Math.Round((cuttingLossKg / normalizedSourceQty) * 100m, 2, MidpointRounding.AwayFromZero);
        var estimatedGrossProfit = Math.Round(totalSalesValue - sourceTotalCost, 2, MidpointRounding.AwayFromZero);
        var estimatedGrossMarginPercent = totalSalesValue > 0m
            ? Math.Round((estimatedGrossProfit / totalSalesValue) * 100m, 2, MidpointRounding.AwayFromZero)
            : 0m;

        return new MeatBreakdownAllocationResult(
            normalizedSourceQty,
            normalizedUnitCost,
            sourceTotalCost,
            allocationMethod,
            totalOutputKg,
            mainMeatOutputKg,
            byProductOutputKg,
            cuttingLossKg,
            yieldPercent,
            mainMeatYieldPercent,
            byProductYieldPercent,
            cuttingLossPercent,
            totalSalesValue,
            estimatedGrossProfit,
            estimatedGrossMarginPercent,
            resultLines);
    }

    private static void DistributeWithExactSum(decimal totalAmount, decimal[] weights, decimal[] target)
    {
        var totalWeight = weights.Sum();
        if (totalWeight <= 0m)
        {
            return;
        }

        var totalCents = decimal.Round(totalAmount * 100m, 0, MidpointRounding.AwayFromZero);
        var remainders = new decimal[weights.Length];
        var allocatedCents = 0m;
        for (var i = 0; i < weights.Length; i++)
        {
            var exactCents = totalCents * weights[i] / totalWeight;
            var wholeCents = decimal.Floor(exactCents);
            target[i] = wholeCents / 100m;
            allocatedCents += wholeCents;
            remainders[i] = exactCents - wholeCents;
        }

        // Allocate remaining pennies to the largest fractions, never a negative last line.
        var pennies = checked((int)(totalCents - allocatedCents));
        foreach (var index in Enumerable.Range(0, weights.Length)
                     .Where(i => weights[i] > 0m)
                     .OrderByDescending(i => remainders[i]).ThenBy(i => i).Take(pennies))
            target[index] += 0.01m;
    }
}
