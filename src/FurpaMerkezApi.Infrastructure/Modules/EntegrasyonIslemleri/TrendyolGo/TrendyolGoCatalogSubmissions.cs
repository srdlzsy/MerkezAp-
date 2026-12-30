using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.TrendyolGo;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

// Catalog creation is supplier-wide. Only the final create call is serialized,
// never the inventory reads or the store-specific follow-ups.
internal sealed class TrendyolGoCatalogSubmissions
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<(long Supplier, string Stock), Entry> recent = new();
    private sealed record Entry(string Barcode, TrendyolGoCatalogBatchSubmission Submission, DateTime Until);

    internal async Task<TrendyolGoCatalogAutoCreateResult> SubmitAsync(
        long supplier, IReadOnlyCollection<TrendyolGoCatalogRow> rows,
        Func<TrendyolGoCatalogRow[], Task<string>> create, CancellationToken token, bool manual = false)
    {
        await gate.WaitAsync(token);
        try
        {
            var now = DateTime.UtcNow;
            foreach (var key in recent.Where(x => x.Value.Until <= now).Select(x => x.Key).ToArray())
                recent.Remove(key);

            var pending = new Dictionary<string, TrendyolGoCatalogBatchSubmission>(StringComparer.Ordinal);
            var selected = new HashSet<string>(StringComparer.Ordinal);
            var createRows = new List<TrendyolGoCatalogRow>();
            var conflicts = 0;
            var tracked = 0;
            foreach (var group in rows.GroupBy(x => x.StockCode.Trim().ToUpperInvariant()))
            {
                var row = group.First();
                if (group.Any(x => x.Barcode != row.Barcode)) { conflicts++; continue; }
                if (recent.TryGetValue((supplier, group.Key), out var previous))
                {
                    if (previous.Barcode != row.Barcode || manual) { conflicts++; continue; }
                    pending[previous.Submission.BatchRequestId] = previous.Submission;
                    selected.Add(row.Barcode!);
                    tracked++;
                }
                else if (row.Status == "Ready") createRows.Add(row);
            }
            if (manual && conflicts > 0)
                throw new InvalidOperationException("Seçimde önceden gönderilmiş veya çakışan stok kodları var. Kataloğu yenileyin.");

            foreach (var batch in createRows.Chunk(1000))
            {
                var id = await create(batch);
                var submission = new TrendyolGoCatalogBatchSubmission(id, batch.Select(x => x.Barcode!).ToArray());
                pending[id] = submission;
                selected.UnionWith(submission.Barcodes);
                foreach (var row in batch)
                    recent[(supplier, row.StockCode.Trim().ToUpperInvariant())] =
                        new(row.Barcode!, submission, DateTime.UtcNow.AddMinutes(20));
            }
            return new(createRows.Count, pending.Keys.ToArray(),
                conflicts == 0 ? null : $"{conflicts} stok kodunda barkod çakışması var.",
                pending.Values.Select(batch => batch with
                {
                    ExpectedBarcodes = batch.Barcodes,
                    Barcodes = batch.Barcodes.Where(selected.Contains).ToArray()
                }).ToArray()) { ReusedCount = tracked };
        }
        finally { gate.Release(); }
    }
}
