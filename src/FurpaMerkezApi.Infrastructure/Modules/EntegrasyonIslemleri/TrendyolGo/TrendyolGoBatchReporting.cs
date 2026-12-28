using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

internal static class TrendyolGoBatchReporting
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static JsonElement Append(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object)
        {
            return response;
        }

        var properties = response.EnumerateObject().ToDictionary(property => property.Name, property => property.Value);
        properties["reporting"] = JsonSerializer.SerializeToElement(FromResponse(response), JsonOptions);
        return JsonSerializer.SerializeToElement(properties);
    }

    public static TrendyolGoBatchReportingDto FromResponse(JsonElement response)
    {
        var total = ReadCount(response, "itemCount");
        var status = ReadStatus(response);
        if (response.ValueKind == JsonValueKind.Object &&
            response.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array &&
            items.GetArrayLength() > 0)
        {
            var succeeded = 0;
            var failedRows = new List<IReadOnlyCollection<string>>();
            foreach (var item in items.EnumerateArray())
            {
                switch (ReadStatus(item))
                {
                    case "SUCCESS":
                    case "SUCCEEDED":
                    case "COMPLETED":
                        succeeded++;
                        break;
                    case "FAILED":
                        failedRows.Add(ReadReasons(item));
                        break;
                }
            }

            var itemCount = Math.Max(total ?? 0, items.GetArrayLength());
            return new(itemCount, succeeded, failedRows.Count,
                itemCount - succeeded - failedRows.Count, "rows",
                TrendyolGoWorkflowIssueClassifier.ClassifyRows(failedRows));
        }

        var failed = ReadCount(response, "failedItemCount");
        var successful = ReadCount(response, "succeededItemCount") ?? ReadCount(response, "successfulItemCount");
        if (status is "COMPLETED" or "SUCCESS" or "SUCCEEDED" && total.HasValue && successful == total)
            failed ??= 0;
        if (status is "COMPLETED" or "SUCCESS" or "SUCCEEDED" && total.HasValue && failed.HasValue && failed <= total)
        {
            successful ??= total - failed;
        }
        else if (status is not ("COMPLETED" or "SUCCESS" or "SUCCEEDED" or "FAILED"))
        {
            successful ??= 0;
            failed ??= 0;
        }

        int? pending = total.HasValue && successful.HasValue && failed.HasValue &&
            successful.Value <= total.Value && failed.Value <= total.Value - successful.Value
            ? total.Value - successful.Value - failed.Value
            : null;
        return new(total, successful, failed, pending, "upstream_counts",
            ReadReasons(response).Select(TrendyolGoWorkflowIssueClassifier.ClassifyOne).ToArray());
    }

    public static TrendyolGoBatchReportingDto FromWorkflow(
        string status,
        int? succeeded,
        int? failed,
        IReadOnlyCollection<TrendyolGoWorkflowIssueDto> issues,
        int? pending = null)
    {
        pending ??= status is "Succeeded" or "PartiallySucceeded" or "Failed" ? 0 : null;
        return new(succeeded.HasValue && failed.HasValue && pending.HasValue ? succeeded + failed + pending : null,
            succeeded, failed, pending, "stored_summary", issues);
    }

    internal static IReadOnlyCollection<string> ReadReasons(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("failureReasons", out var reasons) || reasons.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return reasons.EnumerateArray().Select(reason => reason.ValueKind switch
            {
                JsonValueKind.String => reason.GetString(),
                JsonValueKind.Object => ReadString(reason, "message") ?? ReadString(reason, "reason") ??
                    ReadString(reason, "description") ?? ReadString(reason, "code"),
                _ => null
            }).Where(reason => !string.IsNullOrWhiteSpace(reason)).Select(reason => reason!).ToArray();
    }

    private static string ReadStatus(JsonElement value) => ReadString(value, "status")?.Trim().ToUpperInvariant() ?? string.Empty;

    private static string? ReadString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static int? ReadCount(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var count) && count >= 0 ? count : null;
}
