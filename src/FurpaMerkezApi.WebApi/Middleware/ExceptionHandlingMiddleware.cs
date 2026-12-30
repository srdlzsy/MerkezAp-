using System.ServiceModel;
using System.Text.Json;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Application.Modules.Common.OfflineSync;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.WebApi.Errors;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Middleware;

public sealed class ExceptionHandlingMiddleware(
    RequestDelegate next,
    ILogger<ExceptionHandlingMiddleware> logger)
{
    private static readonly JsonSerializerOptions ProblemDetailsJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task InvokeAsync(HttpContext httpContext)
    {
        try
        {
            await next(httpContext);
        }
        catch (Exception exception) when (httpContext.RequestAborted.IsCancellationRequested)
        {
            // Beklenen iptal zaten HTTP 499 olarak kaydediliyor.
            if (exception is not (OperationCanceledException or ConnectionResetException))
                logger.LogInformation(exception, "Unexpected error during client disconnect.");
            MarkClientClosedRequest(httpContext);
        }
        catch (Exception exception) when (SqlServerExceptionClassifier.IsConnectivityFailure(exception))
        {
            logger.LogError(exception, "A SQL Server connectivity error occurred.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.CreateDatabaseConnectivityError());
        }
        catch (Exception exception) when (SqlServerExceptionClassifier.IsTransientDatabaseFailure(exception))
        {
            logger.LogWarning(exception, "A transient SQL Server operation error occurred after retries were exhausted.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.CreateTransientDatabaseError());
        }
        catch (CompanyProductCompatibilityException exception)
        {
            logger.LogWarning(
                "Company product compatibility validation rejected the operation. OperationName={OperationName}, WarehouseNo={WarehouseNo}, CustomerCode={CustomerCode}, ValidationDate={ValidationDate:yyyy-MM-dd}, StockCodes={StockCodes}",
                exception.OperationName,
                exception.WarehouseNo,
                exception.CustomerCode,
                exception.ValidationDate,
                string.Join(",", exception.StockCodes));
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (CompanyProductAvailabilityException exception)
        {
            logger.LogWarning(
                "Company product availability validation rejected the operation. OperationName={OperationName}, WarehouseNo={WarehouseNo}, StockCodes={StockCodes}",
                exception.OperationName,
                exception.WarehouseNo,
                string.Join(",", exception.StockCodes));
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (DuplicateWarehouseOrderLineException exception)
        {
            logger.LogInformation(
                "Depo siparişi tekrar eden satır nedeniyle reddedildi. OutWarehouseNo={OutWarehouseNo}, InWarehouseNo={InWarehouseNo}, ClientRequestId={ClientRequestId}, ClientVersion={ClientVersion}, Reason={Reason}",
                exception.OutWarehouseNo, exception.InWarehouseNo, exception.ClientRequestId,
                RequestLoggingMiddleware.GetClientVersion(httpContext.Request.Headers), exception.Message);
            await WriteProblemDetailsAsync(httpContext, ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (ArgumentException exception)
        {
            logger.LogInformation(
                "Request validation rejected the operation. Method={Method}, Path={Path}, Reason={Reason}",
                httpContext.Request.Method,
                httpContext.Request.Path,
                exception.Message);
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.LogInformation("An authentication error occurred.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (ForbiddenAccessException exception)
        {
            logger.LogInformation("An authorization error occurred.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (OperationConflictException exception)
        {
            logger.LogInformation(
                "A classified operation conflict occurred. ErrorCode={ErrorCode}, Retryable={Retryable}",
                exception.ErrorCode,
                exception.Retryable);
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (UyumsoftPdfServiceException exception)
        {
            logger.LogWarning(exception, "Uyumsoft PDF service failed. Operation={Operation}", exception.OperationName);
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (InvalidOperationException exception)
        {
            logger.LogInformation(exception, "A conflict error occurred.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (KeyNotFoundException exception)
        {
            logger.LogInformation("A requested resource was not found.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (FileNotFoundException exception)
        {
            logger.LogInformation("A requested file was not found.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (DirectoryNotFoundException exception)
        {
            logger.LogInformation("A requested directory was not found.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (CommunicationException exception)
        {
            logger.LogWarning(exception, "An upstream communication error occurred.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.CreateUpstreamCommunicationError());
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "An upstream HTTP error occurred.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.CreateUpstreamCommunicationError());
        }
        catch (BarcodeResolutionTimeoutException exception)
        {
            logger.LogInformation(
                "A barcode resolution request reached its server-side time limit.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
        catch (TimeoutException exception)
        {
            logger.LogWarning(exception, "An upstream timeout occurred.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.CreateUpstreamTimeoutError());
        }
        catch (TaskCanceledException exception) when (!httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning(exception, "An upstream request was canceled or timed out.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.CreateUpstreamTimeoutError());
        }
        catch (ConnectionResetException exception)
        {
            logger.LogInformation(
                exception,
                "The client connection was reset before the request could be completed.");
            MarkClientClosedRequest(httpContext);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "An unexpected error occurred.");
            await WriteProblemDetailsAsync(
                httpContext,
                ClientErrorMessageResolver.ResolveException(exception));
        }
    }

    private static void MarkClientClosedRequest(HttpContext httpContext)
    {
        if (!httpContext.Response.HasStarted)
        {
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
        }
    }

    private static Task WriteProblemDetailsAsync(
        HttpContext httpContext,
        ResolvedClientError error)
    {
        if (httpContext.RequestAborted.IsCancellationRequested || httpContext.Response.HasStarted)
        {
            return Task.CompletedTask;
        }

        httpContext.Response.StatusCode = error.StatusCode;
        httpContext.Response.ContentType = "application/problem+json";

        var problemDetails = new ProblemDetails
        {
            Status = error.StatusCode,
            Title = error.Title,
            Detail = error.Detail,
            Instance = httpContext.Request.Path
        };

        var correlationId = RequestCorrelation.GetCurrent(httpContext);

        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            problemDetails.Extensions["correlationId"] = correlationId;
        }

        if (!string.IsNullOrWhiteSpace(error.ErrorCode))
        {
            problemDetails.Extensions["errorCode"] = error.ErrorCode;

            if (error.IncludeSafeWriteRecoveryContract)
            {
                var clientDecision = SafeWriteClientContract.Resolve("Failed", error.ErrorCode, error.Retryable);
                problemDetails.Extensions["recoveryState"] = clientDecision.RecoveryState;
                problemDetails.Extensions["recommendedAction"] = clientDecision.RecommendedAction;
            }
        }

        if (error.Retryable.HasValue)
        {
            problemDetails.Extensions["retryable"] = error.Retryable.Value;
        }

        if (error.RelatedClientRequestId.HasValue)
        {
            problemDetails.Extensions["relatedClientRequestId"] = error.RelatedClientRequestId.Value;
        }

        return httpContext.Response.WriteAsJsonAsync(problemDetails, ProblemDetailsJsonOptions);
    }
}
