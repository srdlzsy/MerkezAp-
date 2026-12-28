using FurpaMerkezApi.WebApi.Logging;
using FurpaMerkezApi.WebApi.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Middleware;

public sealed class RequestLoggingMiddlewareTests
{
    [Theory]
    [InlineData(" 1.1.120+4120 ", "1.1.120+4120")]
    [InlineData("1.1.121-rc.2", "1.1.121-rc.2")]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("1.1.120\r\nMessage: injected", null)]
    [InlineData("1.1.120\tother", null)]
    [InlineData("1.1.120?token=value", null)]
    [InlineData("1.1.120+123456789012345678901234567890123", null)]
    [InlineData("1.1.120", null, true)]
    public async Task Summary_OnlyIncludesOneSafeBoundedVersion(string? header, string? expected, bool duplicate = false)
    {
        var logger = new SummaryLogger();
        var middleware = new RequestLoggingMiddleware(_ => Task.CompletedTask, logger, new LogOptions());
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/terminal-installations/heartbeat";
        context.Request.QueryString = new QueryString("?code=private");
        if (header is not null) context.Request.Headers["X-Furpa-Client-Version"] = header;
        if (duplicate) context.Request.Headers.Append("X-Furpa-Client-Version", "1.1.119");

        await middleware.InvokeAsync(context);

        var message = Assert.Single(logger.Messages);
        Assert.StartsWith("HTTP POST /api/terminal-installations/heartbeat responded 200 in ", message);
        Assert.DoesNotContain("private", message);
        Assert.EndsWith(expected is null ? " ms" : $" ms ClientVersion={expected}", message);
        Assert.Equal(expected, logger.ClientVersion);
    }

    [Fact]
    public async Task ClientVersion_DoesNotEnableFastReadLogging()
    {
        var logger = new SummaryLogger();
        var middleware = new RequestLoggingMiddleware(_ => Task.CompletedTask, logger, new LogOptions());
        var context = new DefaultHttpContext();
        context.Request.Method = "GET";
        context.Request.Headers["X-Furpa-Client-Version"] = "1.1.120";

        await middleware.InvokeAsync(context);
        Assert.Empty(logger.Messages);

        context.Response.StatusCode = 404;
        await middleware.InvokeAsync(context);
        Assert.Contains("responded 404", Assert.Single(logger.Messages));
        Assert.Equal("1.1.120", logger.ClientVersion);
    }

    [Theory]
    [InlineData("GET", 200, 999, 1000, false)]
    [InlineData("GET", 200, 1000, 1000, true)]
    [InlineData("GET", 200, 1, 0, true)]
    [InlineData("OPTIONS", 204, 20, 1000, false)]
    [InlineData("HEAD", 200, 10, 1000, false)]
    [InlineData("POST", 201, 10, 1000, true)]
    [InlineData("DELETE", 204, 10, 1000, true)]
    [InlineData("GET", 499, 1, 1000, true)]
    [InlineData("OPTIONS", 403, 1, 1000, true)]
    [InlineData("GET", 500, 1, 1000, true)]
    public void OnlySuccessfulFastReadsAreSkipped(string method, int status, int elapsed, int threshold, bool expected) =>
        Assert.Equal(expected, RequestLoggingMiddleware.ShouldLog(method, status, elapsed, threshold));

    [Theory]
    [InlineData(200, LogLevel.Information)]
    [InlineData(400, LogLevel.Information)]
    [InlineData(401, LogLevel.Information)]
    [InlineData(404, LogLevel.Information)]
    [InlineData(409, LogLevel.Information)]
    [InlineData(499, LogLevel.Information)]
    [InlineData(403, LogLevel.Warning)]
    [InlineData(429, LogLevel.Warning)]
    [InlineData(500, LogLevel.Error)]
    [InlineData(504, LogLevel.Error)]
    public void ResolveLogLevel_SeparatesExpectedControlResponsesFromFailures(
        int statusCode,
        LogLevel expected)
    {
        Assert.Equal(expected, RequestLoggingMiddleware.ResolveLogLevel(statusCode));
    }

    private sealed class LogOptions : IOptionsMonitor<FileLoggingOptions>
    {
        public FileLoggingOptions CurrentValue { get; } = new() { FastReadThresholdMs = 10000 };
        public FileLoggingOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<FileLoggingOptions, string?> listener) => null;
    }

    private sealed class SummaryLogger : ILogger<RequestLoggingMiddleware>
    {
        public List<string> Messages { get; } = [];
        public string? ClientVersion { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            var fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(state);
            ClientVersion = fields.SingleOrDefault(pair => pair.Key == "ClientVersion").Value as string;
        }
    }
}
