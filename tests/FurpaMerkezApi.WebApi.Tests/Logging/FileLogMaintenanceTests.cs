using System.IO.Compression;
using FurpaMerkezApi.WebApi.Logging;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Logging;

public sealed class FileLogMaintenanceTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("furpa-maintenance-").FullName;
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.FromHours(3));

    private string Create(string name, int size = 64, string month = "2026-12")
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, month)).FullName, name);
        File.WriteAllText(file, new string('A', size));
        File.SetLastWriteTimeUtc(file, Now.UtcDateTime.AddDays(-3));
        return file;
    }

    private FileLogMaintenance.Report Run(bool compress = false, int limit = 2048) =>
        FileLogMaintenance.Run(new() { MaintenanceEnabled = true, CompressOldFiles = compress,
            MaxFolderSizeMb = limit }, root, Now, default);

    [Fact]
    public void RetentionUsesCalendarDaysAndOnlyOwnedPaths()
    {
        var removed = new[] { Create("information-2026-12-21.log"), Create("warnings-2026-12-14.002.log.gz"),
            Create("errors-2026-11-28.log", month:"2026-11") };
        var kept = new[] { Create("information-2026-12-22.log"), Create("warnings-2026-12-15.log"),
            Create("errors-2026-11-29.log",month:"2026-11"), Create("information-2026-12-02.log.bak"),
            Create("information-2026-12-03.x.log"), Create("information-2026-11-18.log"),
            Create("other-2026-12-01.log"), Create("information-2026-12-01.log",month:"archive"),
            Create("errors-2026-12-28.log"), Create("warnings-2026-12-30.log") };
        Assert.Equal(3, Run().Deleted);
        Assert.All(removed, f => Assert.False(File.Exists(f)));
        Assert.All(kept, f => Assert.True(File.Exists(f)));
        Assert.Equal(0, Run().Deleted);
    }

    [Fact]
    public void CompressionPreservesContentsAndSkipsFreshAndCurrentFiles()
    {
        var archive = Create("information-2026-12-25.001.log", 1024);
        var today = Create("information-2026-12-28.log");
        var fresh = Create("information-2026-12-27.log");
        File.SetLastWriteTimeUtc(fresh,Now.UtcDateTime.AddHours(-23));
        Assert.Equal(1, Run(true).Compressed);
        Assert.False(File.Exists(archive));
        Assert.True(File.Exists(today));
        Assert.True(File.Exists(fresh));
        using var stream = new GZipStream(File.OpenRead(archive + ".gz"),CompressionMode.Decompress);
        using var reader = new StreamReader(stream);
        Assert.Equal(new string('A',1024),reader.ReadToEnd());
        Assert.Equal(0, Run(true).Compressed);
    }

    [Fact]
    public void QuotaPrefersInformationAndProtectsTodayAndRecentErrors()
    {
        var info = Create("information-2026-12-26.log",800000);
        var warning = Create("warnings-2026-12-22.log",500000);
        var error = Create("errors-2026-12-21.log",400000);
        Assert.Equal(1, Run(limit:1).Deleted);
        Assert.False(File.Exists(info));
        Assert.True(File.Exists(warning));
        var current = Create("information-2026-12-28.log",800000);
        var result = Run(limit:1);
        Assert.True(result.OverLimit);
        Assert.Equal(1200000,result.Bytes);
        Assert.False(File.Exists(warning));
        Assert.True(File.Exists(error));
        Assert.True(File.Exists(current));
    }

    [Fact]
    public void DisabledOrMisconfiguredCleanupKeepsFiles()
    {
        var path = Create("information-2026-12-01.log");
        FileLogMaintenance.Run(new(),root,Now,default);
        Assert.Throws<InvalidOperationException>(() => FileLogMaintenance.Run(
            new() { MaintenanceEnabled=true, InformationRetentionDays=0 },root,Now,default));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void RotationCountsUtf8BytesAndContinuesLastPartAfterRestart()
    {
        var file = Create("information-2026-12-28.log",0);
        new LogFileWriter().Write([new(file,6,"şş"),new(file,6,"ü"),new(file,6,"ü")]);
        new LogFileWriter().Write([new(file,6,"xyz")]);
        Assert.Equal("şşü",File.ReadAllText(file));
        Assert.Equal("üxyz",File.ReadAllText(file[..^4]+".001.log"));
    }

    public void Dispose() => Directory.Delete(root,true);
}
