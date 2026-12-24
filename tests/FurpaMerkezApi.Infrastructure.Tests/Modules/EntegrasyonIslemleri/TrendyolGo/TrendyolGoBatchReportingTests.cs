using System.Text.Json;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoBatchReportingTests
{
    private const string DailyLock = "StoreId: 426688 - İlgili ürünün picker/panel tarafından gün içinde stoğu güncellendiği için gün sonuna kadar güncelleme yapamazsınız.";
    private const string StockClosed = "StoreId: 402535 - Ürününüz stok problemi nedeni ile kapatılmıştır. Satışa tekrar açılması için stok sayınızın artması gerekmektedir.";
    private const string Missing = "StoreId: 426716 - 8681212061922 barkodlu Ürün bulunamadı.";

    [Theory]
    [InlineData(DailyLock, "DAILY_STOCK_LOCK")]
    [InlineData(StockClosed, "STOCK_CLOSED")]
    [InlineData(Missing, "CATALOG_PRODUCT_NOT_FOUND")]
    [InlineData("Barcode 8681212061922 connection timed out", "CONNECTION_ERROR")]
    [InlineData("Unrecognized upstream response", "UPSTREAM_REJECTED")]
    public void Classifier_PreservesExactUpstreamMessages(string message, string code)
    {
        var issue = Assert.Single(TrendyolGoWorkflowIssueClassifier.ClassifyRows([[message]]));

        Assert.Equal(code, issue.Code);
        Assert.Equal(message, issue.RawMessage);
        Assert.Equal(message, Assert.Single(issue.RawMessages!));
        Assert.True(issue.CountIsExact);
        Assert.Equal(1, issue.AffectedItemCount);
        Assert.NotEmpty(issue.RecommendedAction);
    }

    [Fact]
    public void StockClosureAction_RequiresRealStockReconciliation()
    {
        var issue = TrendyolGoWorkflowIssueClassifier.ClassifyOne(StockClosed);

        Assert.Contains("Fiziksel stoğu doğrulayın", issue.RecommendedAction);
        Assert.Contains("yapay stok artışı yapmayın", issue.RecommendedAction);
    }

    [Fact]
    public void WorkbookCounts_CountRowsBeforeDeduplicatingMessagesOrBarcodes()
    {
        var rows = Enumerable.Repeat(Failure(DailyLock), 435)
            .Concat(Enumerable.Repeat(Failure(Missing), 26))
            .Concat(Enumerable.Repeat(Failure(StockClosed), 25)).ToArray();
        var response = JsonSerializer.SerializeToElement(new { status = "COMPLETED", items = rows });

        var parsed = TrendyolGoBatchResultParser.Parse(response);
        var reporting = Assert.IsType<FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo.TrendyolGoBatchReportingDto>(parsed.Reporting);

        Assert.Equal(486, reporting.ItemCount);
        Assert.Equal(486, reporting.FailedItemCount);
        Assert.Equal(0, reporting.SucceededItemCount);
        Assert.Equal(0, reporting.PendingItemCount);
        Assert.Equal(3, parsed.FailureReasons.Count);
        Assert.Equal(435, reporting.Groups.Single(issue => issue.Code == "DAILY_STOCK_LOCK").AffectedItemCount);
        Assert.Equal(26, reporting.Groups.Single(issue => issue.Code == "CATALOG_PRODUCT_NOT_FOUND").AffectedItemCount);
        Assert.Equal(25, reporting.Groups.Single(issue => issue.Code == "STOCK_CLOSED").AffectedItemCount);
        Assert.All(reporting.Groups, issue => Assert.True(issue.CountIsExact));

        var issues = TrendyolGoWorkflowIssueClassifier.Classify(TrendyolGoBatchFollowUpProcessor.BuildFailureMessage(parsed));
        Assert.Equal(reporting.Groups.Select(issue => (issue.Code, issue.AffectedItemCount)),
            issues.Select(issue => (issue.Code, issue.AffectedItemCount)));
        Assert.All(issues, issue => Assert.True(issue.CountIsExact));
    }

    [Fact]
    public void RowCounts_IncludeDuplicateAndMissingBarcodesAndEachCategoryOnlyOncePerRow()
    {
        var response = JsonSerializer.SerializeToElement(new
        {
            status = "COMPLETED",
            itemCount = 99,
            failedItemCount = 99,
            items = new[]
            {
                new { status = "FAILED", barcode = (string?)"same", failureReasons = new[] { DailyLock, DailyLock } },
                new { status = "FAILED", barcode = (string?)"same", failureReasons = new[] { DailyLock } },
                new { status = "FAILED", barcode = (string?)null, failureReasons = Array.Empty<string>() }
            }
        });

        var report = TrendyolGoBatchReporting.FromResponse(response);

        Assert.Equal(3, report.FailedItemCount);
        Assert.Equal(96, report.PendingItemCount);
        Assert.Equal(2, report.Groups.Single(issue => issue.Code == "DAILY_STOCK_LOCK").AffectedItemCount);
        Assert.Equal(1, report.Groups.Single(issue => issue.Code == "UPSTREAM_REJECTED").AffectedItemCount);
    }

    [Theory]
    [InlineData("PROCESSING")]
    [InlineData("COMPLETED")]
    public void PendingRows_AreNeverCountedAsSuccess(string status)
    {
        var response = JsonSerializer.SerializeToElement(new
        {
            status,
            items = new[] { new { status = "SUCCESS" }, new { status = "SUCCEEDED" },
                new { status = "COMPLETED" }, new { status = "PENDING" }, new { status = "PROCESSING" } }
        });

        var report = TrendyolGoBatchReporting.FromResponse(response);

        Assert.Equal(3, report.SucceededItemCount);
        Assert.Equal(2, report.PendingItemCount);
        Assert.Equal(0, report.FailedItemCount);
        Assert.Empty(report.Groups);
    }

    [Theory]
    [InlineData("""{"status":"PROCESSING","itemCount":10,"failedItemCount":2}""", 0, 2, 8)]
    [InlineData("""{"status":"COMPLETED","itemCount":10,"failedItemCount":2}""", 8, 2, 0)]
    [InlineData("""{"status":"FAILED","itemCount":10}""", null, null, null)]
    [InlineData("""{"status":"COMPLETED","itemCount":10,"failedItemCount":12}""", null, 12, null)]
    [InlineData("""{"status":"PROCESSING","itemCount":10,"failedItemCount":8,"succeededItemCount":8}""", 8, 8, null)]
    [InlineData("""{"status":"PROCESSING","itemCount":"invalid"}""", 0, 0, null)]
    public void WithoutRows_UsesExplicitCountsAndLeavesUncertaintyVisible(
        string json, int? succeeded, int? failed, int? pending)
    {
        using var document = JsonDocument.Parse(json);
        var report = TrendyolGoBatchReporting.FromResponse(document.RootElement);

        Assert.Equal("upstream_counts", report.Source);
        Assert.Equal(succeeded, report.SucceededItemCount);
        Assert.Equal(failed, report.FailedItemCount);
        Assert.Equal(pending, report.PendingItemCount);
    }

    [Fact]
    public void LongMessagesAndSeparators_RoundTripAllCodedCountsWithinStoredErrorLimit()
    {
        string[] reasons = [DailyLock, StockClosed, Missing, "barcode mismatch", "brand mapping required",
            "category mapping required", "same request", "price invalid", "connection timed out", "unknown rejection"];
        var response = JsonSerializer.SerializeToElement(new
        {
            status = "COMPLETED",
            items = reasons.Select(reason => Failure(reason + " | extra; " + new string('x', 3000))).ToArray()
        });
        var parsed = TrendyolGoBatchResultParser.Parse(response);
        var error = TrendyolGoBatchFollowUpProcessor.BuildFailureMessage(parsed);
        var task = new TrendyolGoBatchFollowUpTask(Guid.NewGuid(), TrendyolGoBatchFollowUpKind.PriceStock,
            "test", 426716, 116, "{}", DateTime.UtcNow);

        task.MarkPartiallySucceeded("Basarili=0, Hatali=10.", error, DateTime.UtcNow);
        var issues = TrendyolGoWorkflowIssueClassifier.Classify(task.LastError);

        Assert.True(error.Length < 2000);
        Assert.Equal(error, task.LastError);
        Assert.Equal(10, issues.Count);
        Assert.All(issues, issue =>
        {
            Assert.True(issue.CountIsExact);
            Assert.Equal(1, issue.AffectedItemCount);
        });
        Assert.Equal(parsed.Reporting!.Groups.Select(issue => issue.Code), issues.Select(issue => issue.Code));
        Assert.All(parsed.Reporting.Groups, issue => Assert.Contains(" | extra; ", issue.RawMessage));
    }

    [Fact]
    public void EncodedCode_TakesPriorityOverWordsInSample()
    {
        var issue = Assert.Single(TrendyolGoWorkflowIssueClassifier.Classify(
            "[DAILY_STOCK_LOCK] Daily lock (435 urun): barcode missing | extra; price invalid"));

        Assert.Equal("DAILY_STOCK_LOCK", issue.Code);
        Assert.Equal(435, issue.AffectedItemCount);
        Assert.True(issue.CountIsExact);
        Assert.Equal("barcode missing | extra; price invalid", issue.RawMessage);
    }

    [Fact]
    public void LegacyCounts_ArePreservedWithoutClaimingRowAccuracy()
    {
        var issue = Assert.Single(TrendyolGoWorkflowIssueClassifier.Classify("Barkodlu Ürün bulunamadı (20 urun)"));

        Assert.Equal(20, issue.AffectedItemCount);
        Assert.False(issue.CountIsExact);
    }

    private static object Failure(string reason) => new { status = "FAILED", failureReasons = new[] { reason } };
}
