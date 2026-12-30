using System.Text.Json;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.VerilenDepoSiparisleri.Create;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.WebApi.Middleware;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FurpaMerkezApi.WebApi.Tests.Middleware;

public sealed class ExceptionHandlingMiddlewareTests
{
    [Theory]
    [InlineData("GetOutboxDespatchPdf")]
    [InlineData("GetInboxInvoicePdf")]
    [InlineData("GetOutboxInvoicePdf")]
    public async Task InvokeAsync_ReportsPdfServiceFailureAs502AndWarningWithoutLeakingDetails(string operation)
    {
        var logger = new CapturingLogger();
        var error = new UyumsoftPdfServiceException(operation,
            "Could not start conversion. WinApi error code 5. wnvinternal.dat wnvhtmltopdf.dll");
        var middleware = new ExceptionHandlingMiddleware(_ => throw error, logger);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status502BadGateway, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("UPSTREAM_COMMUNICATION_ERROR", body.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal(UyumsoftPdfServiceException.ClientMessage, body.RootElement.GetProperty("detail").GetString());
        Assert.DoesNotContain("wnvinternal", body.RootElement.GetRawText());
        Assert.DoesNotContain("WinApi", body.RootElement.GetRawText());
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Entries).Level);
        Assert.Same(error, logger.Entries[0].Error);
    }

    [Fact]
    public async Task DuplicateWarehouseOrder_ReportsStockAndBothLinesToOlderClients()
    {
        var error = new DuplicateWarehouseOrderLineException(
            new(143, 50, null, null, null, [], ClientRequestId: Guid.NewGuid()), "031720", 5, 6);
        var logger = new CapturingLogger();
        var middleware = new ExceptionHandlingMiddleware(_ => throw error, logger);
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Furpa-Client-Version"] = "1.1.123";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("VALIDATION_ERROR", body.RootElement.GetProperty("errorCode").GetString());
        Assert.Contains("031720 stok kodu 5. ve 6.", body.RootElement.GetProperty("detail").GetString());
        Assert.Contains("1.1.123", Assert.Single(logger.Entries).Message);
    }

    [Fact]
    public async Task InvokeAsync_PreservesPostalCodeValidationForOlderClients()
    {
        const string message = "E-irsaliye gonderilemedi. Cari 32006410 (Firma), adres 1: teslimat adresinin posta kodu eksik. " +
            "Mikro adres kartinda posta kodunu tamamlayip tekrar deneyin.";
        var middleware = new ExceptionHandlingMiddleware(_ => throw new ArgumentException(message),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(message, body.RootElement.GetProperty("detail").GetString());
        Assert.False(FurpaMerkezApi.WebApi.Errors.ClientErrorMessageResolver.ContainsOldClientBlockedEnglishMarker(message));
    }

    private sealed class CapturingLogger : ILogger<ExceptionHandlingMiddleware>
    {
        public List<(LogLevel Level, Exception? Error, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, exception, formatter(state, exception)));
    }

    [Fact]
    public async Task InvokeAsync_Writes504WithClearTurkishDetail_WhenBarcodeResolutionTimesOut()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new BarcodeResolutionTimeoutException(
                new OperationCanceledException()),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/arama-islemleri/barkodlar/8681324000796/cozumle";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status504GatewayTimeout, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        Assert.Equal("Islem zaman asimina ugradi", root.GetProperty("title").GetString());
        Assert.Equal(
            "Barkod sorgusu zaman asimina ugradi. Baglantiyi kontrol edip tekrar deneyin.",
            root.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task InvokeAsync_DoesNotExposeTechnicalDetail_WhenGenericOperationTimesOut()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new TimeoutException("SQL command timeout on internal-host-01."),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status504GatewayTimeout, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        Assert.Equal(
            "Islem zamaninda tamamlanamadi. Lutfen kisa bir sure sonra tekrar deneyin.",
            root.GetProperty("detail").GetString());
        Assert.DoesNotContain("internal-host-01", root.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task InvokeAsync_WritesClearCompanyProductAvailabilityWarning()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new CompanyProductAvailabilityException(
                "Firma mal kabul",
                106,
                ["022786"]),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/mal-kabul-islemleri/firma-mal-kabulleri";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        var detail = root.GetProperty("detail").GetString();
        Assert.Equal("Gecersiz istek", root.GetProperty("title").GetString());
        Assert.Contains("pasif veya DLS", detail);
        Assert.Contains("022786", detail);
        Assert.Contains("Mikro'ya evrak yazilmadi", detail);
    }

    [Fact]
    public async Task InvokeAsync_WritesClearCompanyProductCompatibilityWarning()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new CompanyProductCompatibilityException(
                "Firma mal kabul",
                143,
                "32000257",
                new DateTime(2026, 11, 6),
                ["024257", "024254"]),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/mal-kabul-islemleri/firma-mal-kabulleri";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        var detail = root.GetProperty("detail").GetString();
        Assert.Equal("Gecersiz istek", root.GetProperty("title").GetString());
        Assert.Contains("Firma mal kabul durduruldu", detail);
        Assert.Contains("cari 32000257", detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("depo 143", detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("06.11.2026", detail);
        Assert.Contains("024254, 024257", detail);
        Assert.Contains("Mikro'ya evrak yazilmadi", detail);
    }

    [Fact]
    public async Task InvokeAsync_DoesNotTurnSqlFailureAfterClientAbortIntoConnectivityError()
    {
        using var requestCancellation = new CancellationTokenSource();
        requestCancellation.Cancel();

        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new InvalidOperationException("Operation cancelled by user."),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/test";
        context.RequestAborted = requestCancellation.Token;
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
        Assert.Equal(0, context.Response.Body.Length);
    }

    [Fact]
    public async Task InvokeAsync_DoesNotTurnClientConnectionResetIntoServerError()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new ConnectionResetException("The client has disconnected."),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status499ClientClosedRequest, context.Response.StatusCode);
        Assert.Equal(0, context.Response.Body.Length);
    }

    [Theory]
    [InlineData(OperationConflictErrorCodes.MikroWriteInProgress, true, OperationConflictMessages.MikroWriteInProgress, "Checking", "WaitAndCheck")]
    [InlineData(OperationConflictErrorCodes.MikroWriteQueueBusy, true, OperationConflictMessages.MikroWriteQueueBusy, "NotStarted", "RetrySameRequest")]
    [InlineData(OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed, true, OperationConflictMessages.MikroWriteOutcomeUnconfirmed, "Unknown", "WaitAndCheck")]
    [InlineData(OperationConflictErrorCodes.MikroDocumentIncomplete, true, OperationConflictMessages.MikroDocumentIncomplete, "Incomplete", "WaitAndCheck")]
    [InlineData(OperationConflictErrorCodes.MikroDocumentContentMismatch, false, OperationConflictMessages.MikroDocumentContentMismatch, "Mismatch", "RecheckExisting")]
    [InlineData(OperationConflictErrorCodes.MikroDocumentIdentityConflict, false, OperationConflictMessages.MikroDocumentIdentityConflict, "NotStarted", "EditAndRetry")]
    [InlineData(OperationConflictErrorCodes.MikroDocumentAmbiguous, false, OperationConflictMessages.MikroDocumentAmbiguous, "Ambiguous", "RefineFilters")]
    [InlineData(OperationConflictErrorCodes.ClientRequestPayloadMismatch, false, OperationConflictMessages.ClientRequestPayloadMismatch, "RequestChanged", "RestoreOriginalRequest")]
    [InlineData(OperationConflictErrorCodes.SafeWriteRetryAllowed, true, OperationConflictMessages.SafeWriteRetryAllowed, "Missing", "RetrySameRequest")]
    [InlineData(OperationConflictErrorCodes.SafeWriteUnwrittenExpired, false, OperationConflictMessages.SafeWriteUnwrittenExpired, "Cancelled", "ClearCancelled")]
    public async Task InvokeAsync_WritesLocalizedClassifiedConflictExtensions(
        string errorCode,
        bool retryable,
        string expectedDetail,
        string expectedRecoveryState,
        string expectedRecommendedAction)
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new OperationConflictException(
                errorCode,
                "Raw technical error message.",
                retryable),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        Assert.Equal("Islem cakismasi", root.GetProperty("title").GetString());
        Assert.Equal(errorCode, root.GetProperty("errorCode").GetString());
        Assert.Equal(retryable, root.GetProperty("retryable").GetBoolean());
        Assert.Equal(expectedDetail, root.GetProperty("detail").GetString());
        Assert.Equal(expectedRecoveryState, root.GetProperty("recoveryState").GetString());
        Assert.Equal(expectedRecommendedAction, root.GetProperty("recommendedAction").GetString());
    }

    [Fact]
    public async Task InvokeAsync_HidesTechnicalConflictBehindTurkishMessage()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new InvalidOperationException(
                "The configured execution strategy does not support user-initiated transactions."),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        Assert.Equal("Islem cakismasi", root.GetProperty("title").GetString());
        Assert.Equal(
            "Islem mevcut bir kayitla veya devam eden baska bir islemle cakisti. Ekrani yenileyip tekrar kontrol edin.",
            root.GetProperty("detail").GetString());
        Assert.DoesNotContain("execution strategy", root.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvokeAsync_PreservesPosSequenceConflictDetails()
    {
        const string detail =
            "Mikro POS evrak siralari uyumsuz: sube 111, stok PS111/11850 (04.11.2026), cari PS111/11849 (29.10.2026).";
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new OperationConflictException(
                OperationConflictErrorCodes.MikroPosDocumentSequenceConflict,
                detail,
                retryable: false),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/kasa-islemleri/kasa-hareket-aktarimi/mikro/aktar";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        Assert.Equal(detail, root.GetProperty("detail").GetString());
        Assert.Equal(
            OperationConflictErrorCodes.MikroPosDocumentSequenceConflict,
            root.GetProperty("errorCode").GetString());
        Assert.Equal("SequenceMismatch", root.GetProperty("recoveryState").GetString());
        Assert.Equal("NeedsReview", root.GetProperty("recommendedAction").GetString());
    }

    [Fact]
    public async Task InvokeAsync_MapsFileNotFoundExceptionTo404WithoutExposingServerPath()
    {
        const string detail = @"İncelenmek istenen dosya bulunamadı (Merkez Klasör): \\10.0.0.55\kasa\144\HR091126.160";
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new FileNotFoundException(detail),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/kasa-islemleri/kasa-hareket-aktarimi/hareket-dosyasi/icerik";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        Assert.Equal("Kayit bulunamadi", root.GetProperty("title").GetString());
        Assert.Equal("İstenen dosya bulunamadı.", root.GetProperty("detail").GetString());
        Assert.Equal("FILE_NOT_FOUND", root.GetProperty("errorCode").GetString());
        Assert.DoesNotContain("10.0.0.55", root.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HR091126.160", root.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvokeAsync_TranslatesKnownArgumentExceptionToTurkishWithErrorCode()
    {
        var middleware = new ExceptionHandlingMiddleware(
            _ => throw new ArgumentException("End date can not be earlier than start date."),
            NullLogger<ExceptionHandlingMiddleware>.Instance);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/kasa-islemleri/banknot-takipleri";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        var root = body.RootElement;
        Assert.Equal("Gecersiz istek", root.GetProperty("title").GetString());
        Assert.Equal("Bitiş tarihi başlangıç tarihinden önce olamaz.", root.GetProperty("detail").GetString());
        Assert.Equal("VALIDATION_DATE_RANGE", root.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task InvokeAsync_HidesUnknownArgumentAndInvalidOperationExceptions()
    {
        foreach (var (exception, expectedStatus) in new (Exception, int)[]
                 {
                     (new ArgumentException("Unexpected internal parser token 'foo_bar_99'."), StatusCodes.Status400BadRequest),
                     (new InvalidOperationException("Sequence contains more than one matching element."), StatusCodes.Status409Conflict),
                     (new InvalidOperationException("Violation of PRIMARY KEY constraint 'PK_STOK'. Cannot insert duplicate key."), StatusCodes.Status409Conflict)
                 })
        {
            var middleware = new ExceptionHandlingMiddleware(
                _ => throw exception,
                NullLogger<ExceptionHandlingMiddleware>.Instance);
            var context = new DefaultHttpContext();
            context.Request.Path = "/api/test";
            context.Response.Body = new MemoryStream();

            await middleware.InvokeAsync(context);

            Assert.Equal(expectedStatus, context.Response.StatusCode);
            context.Response.Body.Position = 0;
            using var body = await JsonDocument.ParseAsync(context.Response.Body);
            var raw = body.RootElement.GetRawText();
            Assert.DoesNotContain("foo_bar_99", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Sequence contains", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PRIMARY KEY", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("duplicate key", raw, StringComparison.OrdinalIgnoreCase);
        }
    }
}
