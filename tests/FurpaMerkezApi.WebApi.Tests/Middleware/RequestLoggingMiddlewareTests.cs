using FurpaMerkezApi.WebApi.Middleware;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Middleware;

public sealed class RequestLoggingMiddlewareTests
{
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
}
