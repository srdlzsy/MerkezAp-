using System.Diagnostics;
using FurpaMerkezApi.WebApi.Logging;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.WebApi.Middleware;

public sealed class RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger,
    IOptionsMonitor<FileLoggingOptions> options)
{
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
                logger.Log(ResolveLogLevel(status),
                    "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMilliseconds} ms",
                    method, httpContext.Request.Path, status, Math.Round(elapsed, 2));
            }
            else
            {
                FileLogDiagnostics.CountSkippedRead();
            }
        }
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
