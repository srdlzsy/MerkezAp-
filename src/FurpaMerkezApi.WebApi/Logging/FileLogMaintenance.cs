using System.Globalization;
using System.IO.Compression;

namespace FurpaMerkezApi.WebApi.Logging;

internal static class FileLogMaintenance
{
    internal sealed record Report(int Deleted, int Compressed, int Failed, long Bytes, bool OverLimit);
    private sealed record Entry(FileInfo File, DateOnly Date, int Priority, int Days);

    internal static Report Run(FileLoggingOptions options, string root, DateTimeOffset now, CancellationToken token)
    {
        var directory = new DirectoryInfo(root);
        if (!options.Enabled || !options.MaintenanceEnabled || !directory.Exists || IsLink(directory))
            return new(0, 0, 0, 0, false);

        var policies = new[]
        {
            (Prefix: options.InformationFilePrefix, Days: options.InformationRetentionDays),
            (Prefix: options.WarningFilePrefix, Days: options.WarningRetentionDays),
            (Prefix: options.ErrorFilePrefix, Days: options.ErrorRetentionDays)
        };
        if (policies.Any(p => string.IsNullOrWhiteSpace(p.Prefix) || p.Days < 1) ||
            policies.Select(p => p.Prefix).Distinct(StringComparer.OrdinalIgnoreCase).Count() != policies.Length ||
            options.MaxFolderSizeMb < 1 || string.IsNullOrWhiteSpace(options.BasePath) ||
            directory.Parent is null || options.BasePath.Trim() is "." or "..")
            throw new InvalidOperationException("Geçersiz log bakım ayarı. Dosyalar korunuyor.");

        var today = DateOnly.FromDateTime(now.DateTime);
        var files = new List<Entry>();
        var deleted = 0;
        var compressed = 0;
        var failed = 0;
        long bytes = 0;
        // İki IIS süreci aynı anda arşivleme yapmasın.
        using var lease = new FileStream(Path.Combine(root, ".furpa-log-maintenance.lock"),
            FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        foreach (var month in directory.EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if (IsLink(month) || !DateOnly.TryParseExact(month.Name + "-01", "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) continue;
            foreach (var file in month.EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                if (IsLink(file)) continue;
                for (var i = 0; i < policies.Length; i++)
                {
                    var (prefix, days) = policies[i];
                    if (!TryDate(file.Name, prefix, month.Name, out var date)) continue;
                    files.Add(new(file, date, i, days));
                    bytes += file.Length;
                    break;
                }
            }
        }

        var limit = options.MaxFolderSizeMb * 1024L * 1024;
        var candidates = files.Where(f => f.Date < today).OrderBy(f => f.Priority).ThenBy(f => f.Date).ToList();
        var evictable = new List<FileInfo>();
        foreach (var entry in candidates)
        {
            token.ThrowIfCancellationRequested();
            var file = entry.File;
            try
            {
                var size = file.Length;
                if (today.DayNumber - entry.Date.DayNumber >= entry.Days)
                {
                    file.Delete();
                    bytes -= size;
                    deleted++;
                    continue;
                }
                if (options.CompressOldFiles && file.Extension == ".log" &&
                         file.LastWriteTimeUtc <= now.UtcDateTime.AddDays(-1) && !File.Exists(file.FullName + ".gz"))
                {
                    var archive = Compress(file, token);
                    bytes += archive.Length - size;
                    file = archive;
                    compressed++;
                }
                if (entry.Priority < 2) evictable.Add(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
        }

        if (bytes > limit)
        {
            // Kota için önce eski bilgi, sonra uyarı dosyaları. Hatalar saklama süresini tamamlar.
            foreach (var file in evictable)
            {
                token.ThrowIfCancellationRequested();
                if (bytes <= limit) break;
                file.Refresh();
                if (!file.Exists || IsLink(file)) continue;
                try
                {
                    var size = file.Length;
                    file.Delete();
                    bytes -= size;
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
            }
        }
        return new(deleted, compressed, failed, bytes, bytes > limit);
    }

    private static bool IsLink(FileSystemInfo file) => (file.Attributes & FileAttributes.ReparsePoint) != 0;

    // Yalnız prefix-yyyy-MM-dd[.NNN].log[.gz] ve tarihle aynı ay klasörü.
    private static bool TryDate(string name, string prefix, string month, out DateOnly date)
    {
        date = default;
        if (!name.StartsWith(prefix + "-" + month + "-", StringComparison.Ordinal)) return false;
        if (name.EndsWith(".gz", StringComparison.Ordinal)) name = name[..^3];
        if (!name.EndsWith(".log", StringComparison.Ordinal)) return false;
        var value = name.AsSpan(prefix.Length + 1, name.Length - prefix.Length - 5);
        if (value.Length > 10 && (value.Length < 14 || value[10] != '.' ||
            !int.TryParse(value[11..], NumberStyles.None, CultureInfo.InvariantCulture, out var part) || part <= 0))
            return false;
        return value.Length >= 10 && DateOnly.TryParseExact(value[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out date);
    }

    private static FileInfo Compress(FileInfo source, CancellationToken token)
    {
        var target = source.FullName + ".gz";
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = new FileStream(source.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    gzip.Write(buffer, 0, read);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, target);
            source.Delete();
            return new FileInfo(target);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
