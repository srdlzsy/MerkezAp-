using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Domain.Entities;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoIssueReviewTests
{
    [Theory]
    [InlineData(50, 5, 3, false)]
    [InlineData(150, 50, 3, true)]
    [InlineData(75, 50, 3, false)]
    [InlineData(150, 50, 1, false)]
    [InlineData(150, 0, 3, false)]
    public void Bulk_verification_compares_request_rounds(int count, int pages, int parallelism, bool expected) =>
        Assert.Equal(expected, TrendyolGoPriceStockWorkbench.PreferCompleteCatalog(count, pages, parallelism));

    [Fact]
    public async Task Same_store_verifications_share_one_read_but_never_use_a_catalog_older_than_the_failure()
    {
        var catalog = new TrendyolGoIssueCatalog();
        var calls = 0;
        var options = new TrendyolGoOptions();
        async Task<TrendyolGoPriceStockWorkbench.CatalogPage> Load(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            await Task.Yield();
            return new(1, 1, [new("B1","name",10,5)]);
        }
        Task<TrendyolGoPriceStockWorkbench.CatalogPage> Read(DateTime cutoff, int warehouse = 100) =>
            catalog.ReadAsync(options, warehouse, cutoff, ["A","B","C","D"], (_,_)=>throw new Exception(), Load, default);
        await Task.WhenAll(Enumerable.Range(1,10).Select(_ => Read(DateTime.MinValue)));
        Assert.Equal(1, calls);
        await Read(DateTime.UtcNow.AddSeconds(1));
        await Read(DateTime.MinValue, 101);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Incomplete_or_cancelled_reads_do_not_poison_the_next_review()
    {
        var catalog = new TrendyolGoIssueCatalog();
        var calls = 0;
        Task<TrendyolGoPriceStockWorkbench.CatalogPage> Read(CancellationToken token) =>
            catalog.ReadAsync(new(), 100, DateTime.MinValue, ["A","B","C","D"], (_,_)=>throw new Exception(),
                _ => Task.FromResult(new TrendyolGoPriceStockWorkbench.CatalogPage(1, ++calls == 1 ? 2 : 1,
                    [new("B","name",10,5)])), token);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>Read(default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Read(new CancellationToken(true)));
        Assert.Single((await Read(default)).Products);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Exact_barcode_avoids_paging_and_missing_or_ambiguous_barcode_requires_full_catalog()
    {
        var catalog = new TrendyolGoIssueCatalog();
        var calls = 0;
        var options = new TrendyolGoOptions();
        var full = new TrendyolGoPriceStockWorkbench.CatalogPage(1, 2, [new("B1","name",10,5),new("B2","alt",9,3)]);
        Task<TrendyolGoPriceStockWorkbench.CatalogPage> Read(string code) =>
            catalog.ReadAsync(options, 100, DateTime.MinValue, [code],
                (b,_) => Task.FromResult(b == "B1" ? new TrendyolGoPriceStockWorkbench.CatalogPage(1,1,[full.Products.First()]) : full),
                _ => { calls++; return Task.FromResult(full); }, default);
        Assert.Single((await Read("B1")).Products);
        Assert.Equal(0, calls);
        Assert.Same(full, await Read("B2"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Fallback_preserves_duplicate_target_barcodes_and_ignores_other_products()
    {
        var pending = new TrendyolGoIssueRow(1,101,"A","S","PriceStock","UNKNOWN","Unchecked");
        var candidates = TrendyolGoPriceStockWorkbench.ReviewCandidates(
            [new("B","alternate",1,1,StockCode:" s "), new("B","conflict",2,2,StockCode:"X"),
             new("C","other",3,3,StockCode:"Y")], [pending]);
        Assert.Equal(2, candidates.Length);
        Assert.All(candidates,p => Assert.Equal("B",p.Barcode));
    }

    [Fact]
    public void Review_is_isolated_from_normal_bulk_dispatch_and_consumed_at_most_once()
    {
        var co = new TrendyolGoPriceStockSnapshotCoordinator();
        var snapshot = new TrendyolGoPriceStockSnapshot(1,101,"name",0,1,0,"token",DateTime.UtcNow,[],[]);
        co.Catalog(1).Retry = snapshot;
        Assert.Null(co.ResolveDispatch(1,"token",TrendyolGoPriceStockDispatchMode.AllExisting));
        Assert.Null(co.ResolveDispatch(2,"token",TrendyolGoPriceStockDispatchMode.Selected));
        Assert.Same(snapshot,co.ResolveDispatch(1,"token",TrendyolGoPriceStockDispatchMode.Selected));
        Assert.Null(co.ResolveDispatch(1,"token",TrendyolGoPriceStockDispatchMode.Selected));
        co.Catalog(1).Retry = snapshot;
        co.Catalog(2).Retry = snapshot with { StoreId = 2 };
        co.InvalidateReviews(System.Text.Json.JsonSerializer.SerializeToElement(new { items = new[]{new { storeId = 1 }} }));
        Assert.Null(co.Catalog(1).Retry);
        Assert.NotNull(co.Catalog(2).Retry);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"content":[],"totalElements":1}""")]
    [InlineData("""{"content":[],"totalPages":2}""")]
    public void Partial_products_response_cannot_be_treated_as_no_match(string json)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Throws<InvalidOperationException>(() => TrendyolGoProductChecks.ReadCompleteResult(doc.RootElement));
    }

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
