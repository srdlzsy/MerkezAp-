using System.Globalization;
using System.Text;

namespace FurpaMerkezApi.WebApi.Logging;

internal readonly record struct FileEntry(string Path, long MaxBytes, string Text);

internal sealed class LogFileWriter
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly object gate = new();
    private readonly Dictionary<string, int> parts = new(StringComparer.OrdinalIgnoreCase);

    internal void Write(IEnumerable<FileEntry> entries)
    {
        lock (gate)
        {
            foreach (var batch in entries.GroupBy(e => (e.Path, e.MaxBytes)))
            {
                try
                {
                    WriteBatch(batch.Key.Path, batch.Key.MaxBytes, batch);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    FileLogDiagnostics.Failed(batch.Count(), ex);
                }
            }
        }
    }

    private void WriteBatch(string path, long limit, IEnumerable<FileEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!parts.TryGetValue(path, out var part))
        {
            if (parts.Count >= 16) parts.Clear();
            part = FindLastPart(path);
        }

        StreamWriter? writer = null;
        long size = 0;
        try
        {
            foreach (var entry in entries)
            {
                var bytes = Utf8.GetByteCount(entry.Text);
                while (writer is null || (size > 0 && size + bytes > limit))
                {
                    if (writer != null)
                    {
                        writer.Dispose();
                        part++;
                    }
                    var name = part == 0 ? path : path[..^4] + "." + part.ToString("D3", CultureInfo.InvariantCulture) + ".log";
                    var stream = Open(name);
                    writer = new StreamWriter(stream, Utf8);
                    size = stream.Length;
                    parts[path] = part;
                }
                // Bir kayıt sınırı tek başına aşarsa hata izini bölmeden tek parçada sakla.
                writer.Write(entry.Text);
                size += bytes;
            }
        }
        finally
        {
            writer?.Dispose();
        }
    }

    private static int FindLastPart(string path)
    {
        var prefix = Path.GetFileNameWithoutExtension(path) + ".";
        var last = 0;
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.log"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var part))
                last = Math.Max(part, last);
        }
        return last;
    }

    private static FileStream Open(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(attempt * 20);
            }
        }
    }
}

internal static class FileLogDiagnostics
{
    private static long skippedReads;
    private static long failed;
    private static long lastReport;

    internal static long FailedCount => Interlocked.Read(ref failed);
    internal static void CountSkippedRead() => Interlocked.Increment(ref skippedReads);
    internal static long TakeSkippedReads() => Interlocked.Exchange(ref skippedReads, 0);

    internal static void Failed(int count, Exception? error = null)
    {
        var total = Interlocked.Add(ref failed, count);
        var now = DateTime.UtcNow.Ticks;
        var previous = Interlocked.Read(ref lastReport);
        if (now - previous < TimeSpan.TicksPerMinute ||
            Interlocked.CompareExchange(ref lastReport, now, previous) != previous) return;
        // Aynı dosya sağlayıcısına tekrar log yazıp sonsuz döngü oluşturma.
        try { Console.Error.WriteLine($"API log kaybı veya belirsiz yazma. Toplam={total}, neden={error?.GetType().Name ?? "Kuyruk dolu"}"); }
        catch (IOException) { }
    }
}
