using System.Diagnostics;
using FurpaMerkezApi.WebApi.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.WebApi.Middleware;

public sealed class RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger,
    IOptionsMonitor<FileLoggingOptions> options)
{
    private const string Summary = "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMilliseconds} ms";

    public async Task InvokeAsync(HttpContext httpContext)
    {
        var started = Stopwatch.GetTimestamp();
        var completed = false;
        try
        {
            await next(httpContext);
            completed = true;
        }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var status = completed ? httpContext.Response.StatusCode :
                httpContext.RequestAborted.IsCancellationRequested ? 499 : 500;
            var method = httpContext.Request.Method;
            if (ShouldLog(method, status, elapsed, options.CurrentValue.FastReadThresholdMs))
            {
                var level = ResolveLogLevel(status);
                var path = httpContext.Request.Path;
                var duration = Math.Round(elapsed, 2);
                if (GetClientVersion(httpContext.Request.Headers) is { } version)
                    logger.Log(level, Summary + " ClientVersion={ClientVersion}", method, path, status, duration, version);
                else
                    logger.Log(level, Summary, method, path, status, duration);
            }
            else
            {
                FileLogDiagnostics.CountSkippedRead();
            }
        }
    }

    internal static string? GetClientVersion(IHeaderDictionary headers)
    {
        if (!headers.TryGetValue("X-Furpa-Client-Version", out var values) || values.Count != 1 ||
            values[0] is not { Length: > 0 and <= 40 } raw) return null;

        var value = raw.Trim(' ');
        var start = value.StartsWith('v') || value.StartsWith('V') ? 1 : 0;
        if (value.Length <= start || !char.IsAsciiDigit(value[start])) return null;

        return value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '-')
            ? value
            : null;
    }

    internal static bool ShouldLog(string method, int status, double elapsedMs, int thresholdMs) =>
        thresholdMs <= 0 || status is < 200 or >= 300 || elapsedMs >= thresholdMs ||
        !(HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method));

    internal static LogLevel ResolveLogLevel(int statusCode) =>
        statusCode >= 500
            ? LogLevel.Error
            : statusCode is
                StatusCodes.Status400BadRequest or
                StatusCodes.Status401Unauthorized or
                StatusCodes.Status404NotFound or
                StatusCodes.Status409Conflict or
                StatusCodes.Status499ClientClosedRequest
                ? LogLevel.Information
            : statusCode >= 400
                ? LogLevel.Warning
                : LogLevel.Information;
}
