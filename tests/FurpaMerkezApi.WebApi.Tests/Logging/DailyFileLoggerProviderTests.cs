using FurpaMerkezApi.WebApi.Logging;
using FurpaMerkezApi.WebApi.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Logging;

public sealed class DailyFileLoggerProviderTests
{
    [Fact]
    public async Task HttpLog_PreservesFailureStatusWithoutSavingQueryParameters()
    {
        var root = Directory.CreateTempSubdirectory("http-log-").FullName;
        try
        {
            var options = new StaticOptionsMonitor<FileLoggingOptions>(
                new() { BasePath = root, FastReadThresholdMs = 10000 });
            using var provider = new DailyFileLoggerProvider(options, new TestHostEnvironment(root));
            using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));
            var middleware = new RequestLoggingMiddleware(_ => Task.CompletedTask,
                factory.CreateLogger<RequestLoggingMiddleware>(), options);
            var context = new DefaultHttpContext();
            context.Request.Method = "GET";
            context.Request.Path = "/api/products";
            context.Request.QueryString = new QueryString("?code=secret-value");
            await middleware.InvokeAsync(context);
            Assert.Empty(Directory.GetFiles(root, "*.log", SearchOption.AllDirectories));
            context.Response.StatusCode = 404;
            await middleware.InvokeAsync(context);
            var text = ReadSingleLog(root, "information-*.log");
            Assert.Contains("/api/products responded 404", text);
            Assert.DoesNotContain("secret-value", text);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void BufferedLogger_DrainsConcurrentMessagesAndPersistsErrorsImmediately()
    {
        var root = Directory.CreateTempSubdirectory("log-queue-").FullName;
        try
        {
            var options = new FileLoggingOptions { BasePath = root, UseBackgroundWriter = true };
            using (var provider = new DailyFileLoggerProvider(
                new StaticOptionsMonitor<FileLoggingOptions>(options), new TestHostEnvironment(root)))
            {
                var logger = provider.CreateLogger("Test");
                Parallel.For(0, 512, n => logger.LogInformation("Record {Number}", n));
                logger.LogError("urgent");
                Assert.Contains("urgent", ReadSingleLog(root, "errors-*.log"));
            }
            var messages = ReadSingleLog(root, "information-*.log").Split(Environment.NewLine)
                .Where(line => line.StartsWith("Message: Record ")).ToArray();
            Assert.Equal(512, messages.Length);
            Assert.Equal(512, messages.Distinct().Count());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Logger_DoesNotBreakCallerWhenDailyFileIsTemporarilyLocked()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"furpa-log-lock-test-{Guid.NewGuid():N}");
        var monthPath = Path.Combine(rootPath, DateTimeOffset.Now.ToString("yyyy-MM"));
        var logPath = Path.Combine(monthPath, $"information-{DateTimeOffset.Now:yyyy-MM-dd}.log");
        Directory.CreateDirectory(monthPath);

        try
        {
            using var lockStream = new FileStream(logPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var options = new FileLoggingOptions
            {
                BasePath = rootPath,
                InformationFilePrefix = "information",
                WarningFilePrefix = "warnings",
                ErrorFilePrefix = "errors",
                MinimumLevel = LogLevel.Information
            };
            using var provider = new DailyFileLoggerProvider(
                new StaticOptionsMonitor<FileLoggingOptions>(options),
                new TestHostEnvironment(rootPath));
            var logger = provider.CreateLogger("LockedFileTest");

            var exception = Record.Exception(() => logger.LogInformation("locked-file-entry"));

            Assert.Null(exception);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public void Logger_WritesEachLevelToItsOwnDailyFile()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), $"furpa-log-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(rootPath);

        try
        {
            var options = new FileLoggingOptions
            {
                BasePath = rootPath,
                InformationFilePrefix = "information",
                WarningFilePrefix = "warnings",
                ErrorFilePrefix = "errors",
                MinimumLevel = LogLevel.Information
            };
            using var provider = new DailyFileLoggerProvider(
                new StaticOptionsMonitor<FileLoggingOptions>(options),
                new TestHostEnvironment(rootPath));
            var logger = provider.CreateLogger("LogSeparationTest");

            logger.LogInformation("information-entry");
            logger.LogWarning("warning-entry");
            logger.LogError("error-entry");
            logger.LogCritical("critical-entry");

            var information = ReadSingleLog(rootPath, "information-*.log");
            var warnings = ReadSingleLog(rootPath, "warnings-*.log");
            var errors = ReadSingleLog(rootPath, "errors-*.log");

            Assert.Contains("information-entry", information);
            Assert.DoesNotContain("warning-entry", information);
            Assert.DoesNotContain("error-entry", information);
            Assert.Contains("warning-entry", warnings);
            Assert.DoesNotContain("information-entry", warnings);
            Assert.DoesNotContain("error-entry", warnings);
            Assert.Contains("error-entry", errors);
            Assert.Contains("critical-entry", errors);
            Assert.DoesNotContain("warning-entry", errors);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static string ReadSingleLog(string rootPath, string pattern)
    {
        var path = Assert.Single(Directory.GetFiles(rootPath, pattern, SearchOption.AllDirectories));
        return File.ReadAllText(path);
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    private sealed class TestHostEnvironment(string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "FurpaMerkezApi.WebApi.Tests";
        public string ContentRootPath { get; set; } = contentRootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
