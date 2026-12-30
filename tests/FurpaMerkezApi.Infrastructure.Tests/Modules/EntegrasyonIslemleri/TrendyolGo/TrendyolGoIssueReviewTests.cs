using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoIssueReviewTests
{
    [Theory]
    [InlineData("Girilen id'ye ait bir listing bulunamadı. Id: abc", "LISTING_MISSING")]
    [InlineData("Aynı stok koda sahip ürününüz mevcuttur.", "STOCK_CODE_EXISTS")]
    public void Provider_reasons_are_actionable(string reason, string code)
    {
        Assert.Equal(code, TrendyolGoWorkflowIssueClassifier.ClassifyOne(reason).Code);
        Assert.Equal(code, TrendyolGoWorkflowIssueClassifier.ClassifyOne($"[{code}] mesaj (2 urun):").Code);
    }

    [Fact]
    public async Task Concurrent_stores_share_supplier_submission_but_keep_independent_tracking()
    {
        var submissions = new TrendyolGoCatalogSubmissions();
        var row = new TrendyolGoCatalogRow("S", "Ürün", "123", "B", 1, "C", 2, 10, 5m, "Ready", null);
        var calls = 0;
        async Task<string> Create(TrendyolGoCatalogRow[] batch)
        {
            Interlocked.Increment(ref calls);
            await Task.Yield();
            return "provider";
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 27)
            .Select(_ => submissions.SubmitAsync(1, [row], Create, default)));
        Assert.Equal(1, calls);
        Assert.Equal(26, results.Sum(x => x.ReusedCount));
        Assert.All(results, x => Assert.Equal("provider", Assert.Single(x.BatchRequestIds)));
        var keys = results.Select((_, i) => TrendyolGoBatchFollowUpQueue.CatalogKey(
            "provider", i, TrendyolGoBatchFollowUpKind.CatalogThenPriceStock, ["123"])).ToArray();
        Assert.Equal(27, keys.Distinct().Count());
        Assert.All(keys, key => Assert.Equal("provider", TrendyolGoBatchFollowUpQueue.ProviderId(key)));
        var conflict = await submissions.SubmitAsync(1, [row with { Barcode = "456" }], Create, default);
        Assert.Empty(conflict.BatchRequestIds);
        await submissions.SubmitAsync(2, [row], Create, default);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Reused_catalog_batch_tracks_only_requested_items_and_verifies_full_result()
    {
        var submissions = new TrendyolGoCatalogSubmissions();
        var row = new TrendyolGoCatalogRow("S", "Ürün", "123", "B", 1, "C", 2, 10, 5m, "Ready", null);
        await submissions.SubmitAsync(1, [row, row with { StockCode = "T", Barcode = "456" }],
            _ => Task.FromResult("shared"), default);
        var reused = await submissions.SubmitAsync(1, [row], _ => throw new InvalidOperationException(), default);
        var batch = Assert.Single(reused.BatchSubmissions!);
        Assert.Equal("123", Assert.Single(batch.Barcodes));
        Assert.Equal(2, batch.ExpectedBarcodes!.Count);
    }

    [Fact]
    public void Shared_catalog_result_is_limited_to_the_store_subset()
    {
        var item = new TrendyolGoDeferredPriceStockItem("123", "S", 10, 1, 1, "ADET", 0, 0, 0, null, null, 3);
        var payload = new TrendyolGoBatchFollowUpPayload([item], ["123", "456"]);
        var parsed = new TrendyolGoParsedBatchResult("COMPLETED", true, false, 2, 1,
            new HashSet<string> { "123" }, new HashSet<string> { "456" }, []);
        Assert.True(TrendyolGoBatchFollowUpProcessor.MatchesSubmission(payload, parsed));
        var scoped = TrendyolGoBatchFollowUpProcessor.StoreResult(payload, parsed);
        Assert.Empty(scoped.FailedBarcodes);
        Assert.Equal("123", Assert.Single(scoped.SuccessfulBarcodes));
    }

    [Theory]
    [InlineData("SaleStatus", false, "Closed")]
    [InlineData("SaleStatus", true, "Inspect")]
    [InlineData("SaleStatus", null, "Inspect")]
    [InlineData("StockOnly", false, "Inspect")]
    [InlineData("PriceStock", false, "Ready")]
    public void Review_requires_positive_evidence(string kind, bool? onSale, string state)
    {
        var row = new TrendyolGoIssueRow(1, 101, "123", "S", kind, "CATALOG_PRODUCT_NOT_FOUND", "Unchecked");
        var product = new TrendyolGoPriceStockWorkbench.TrendyolProduct("456", "P", null, null, StockCode: "S", OnSale: onSale);
        var value = new TrendyolGoPriceStockRow("456", "S", "P", null, null, 20, 12, "Ready", null);
        Assert.Equal(state, TrendyolGoIssueReview.Evaluate(row, [product], value).State);
        Assert.Equal("Inspect", TrendyolGoIssueReview.Evaluate(row, [product, product], value).State);
        Assert.Equal("Inspect", TrendyolGoIssueReview.Evaluate(row, [product], value with { StockCode = "other" }).State);
        Assert.Equal("Locked", TrendyolGoIssueReview.Evaluate(row with { State = "Locked" }, [product], value).State);
    }
}
