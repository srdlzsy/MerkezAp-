using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal static class TrendyolGoBatchResultParser
{
    public static TrendyolGoParsedBatchResult Parse(JsonElement response)
    {
        var status = ReadString(response, "status")?.ToUpperInvariant() ?? string.Empty;
        var itemCount = ReadInt(response, "itemCount") ?? 0;
        var failedItemCount = ReadInt(response, "failedItemCount") ?? 0;
        var successfulBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var failedBarcodes = new HashSet<string>(StringComparer.Ordinal);
        var failureReasons = new List<string>();
        var failureReasonsByBarcode = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        AppendFailureReasons(response, failureReasons);

        if (response.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            if (itemCount == 0)
            {
                itemCount = items.GetArrayLength();
            }

            foreach (var item in items.EnumerateArray())
            {
                var itemStatus = ReadString(item, "status")?.ToUpperInvariant() ?? string.Empty;
                var barcode = TryReadBarcode(item);
                if (itemStatus is "SUCCESS" or "SUCCEEDED" or "COMPLETED" && barcode is not null)
                {
                    successfulBarcodes.Add(barcode);
                }
                else if (itemStatus == "FAILED")
                {
                    var itemReasons = new List<string>();
                    AppendFailureReasons(item, itemReasons);
                    foreach (var reason in itemReasons)
                    {
                        failureReasons.Add(reason);
                    }

                    if (barcode is not null)
                    {
                        failedBarcodes.Add(barcode);
                        if (itemReasons.Count > 0)
                        {
                            if (!failureReasonsByBarcode.TryGetValue(barcode, out var existing))
                            {
                                existing = [];
                                failureReasonsByBarcode[barcode] = existing;
                            }

                            existing.AddRange(itemReasons);
                        }
                    }
                }
            }

            if (failedItemCount == 0)
            {
                failedItemCount = failedBarcodes.Count;
            }
        }

        var readonlyByBarcode = failureReasonsByBarcode.ToDictionary(
            kvp => kvp.Key,
            kvp => (IReadOnlyCollection<string>)kvp.Value.Distinct(StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);

        var reporting = TrendyolGoBatchReporting.FromResponse(response);
        var complete = status is "COMPLETED" or "SUCCESS" or "SUCCEEDED" &&
            reporting.PendingItemCount == 0 && reporting.ItemCount is > 0 &&
            (ReadInt(response, "itemCount") is not int total || total == reporting.ItemCount) &&
            (ReadInt(response, "failedItemCount") is not int failures || failures == reporting.FailedItemCount) &&
            (ReadInt(response, "successfulItemCount") is not int successes || successes == reporting.SucceededItemCount) &&
            (ReadInt(response, "succeededItemCount") is not int succeeded || succeeded == reporting.SucceededItemCount) &&
            (ReadInt(response, "pendingItemCount") ?? 0) == 0;
        return new TrendyolGoParsedBatchResult(
            status,
            complete,
            status == "FAILED",
            itemCount,
            reporting.FailedItemCount ?? failedItemCount,
            successfulBarcodes,
            failedBarcodes,
            failureReasons.Distinct(StringComparer.Ordinal).ToArray(),
            readonlyByBarcode,
            reporting);
    }

    private static string? TryReadBarcode(JsonElement item)
    {
        var directBarcode = ReadString(item, "barcode");
        if (!string.IsNullOrWhiteSpace(directBarcode))
        {
            return directBarcode;
        }

        if (!item.TryGetProperty("requestItem", out var requestItem) || requestItem.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return ReadString(requestItem, "barcode")
            ?? ReadNestedString(requestItem, "product", "productBarcode")
            ?? ReadNestedString(requestItem, "product", "barcode")
            ?? ReadNestedString(requestItem, "request", "barcode");
    }

    private static string? ReadNestedString(JsonElement value, string parentName, string name) =>
        value.TryGetProperty(parentName, out var parent) && parent.ValueKind == JsonValueKind.Object
            ? ReadString(parent, name)
            : null;

    private static string? ReadFailureReason(JsonElement reason)
    {
        if (reason.ValueKind == JsonValueKind.String)
        {
            return reason.GetString();
        }

        if (reason.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return ReadString(reason, "message")
            ?? ReadString(reason, "reason")
            ?? ReadString(reason, "description")
            ?? ReadString(reason, "code");
    }

    private static void AppendFailureReasons(JsonElement value, ICollection<string> target)
    {
        if (!value.TryGetProperty("failureReasons", out var reasons) || reasons.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var reason in reasons.EnumerateArray().Select(ReadFailureReason))
        {
            if (!string.IsNullOrWhiteSpace(reason))
            {
                target.Add(reason);
            }
        }
    }

    private static string? ReadString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String
            ? property.GetString()?.Trim()
            : null;

    private static int? ReadInt(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.Number &&
        property.TryGetInt32(out var result)
            ? result
            : null;
}

internal sealed record TrendyolGoParsedBatchResult(
    string Status,
    bool IsCompleted,
    bool IsFailed,
    int ItemCount,
    int FailedItemCount,
    IReadOnlySet<string> SuccessfulBarcodes,
    IReadOnlySet<string> FailedBarcodes,
    IReadOnlyCollection<string> FailureReasons,
    IReadOnlyDictionary<string, IReadOnlyCollection<string>>? FailureReasonsByBarcode = null,
    TrendyolGoBatchReportingDto? Reporting = null);
