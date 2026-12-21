using System.Text.RegularExpressions;
using FurpaMerkezApi.Application.Common.Errors;
using FurpaMerkezApi.Application.Modules.AramaIslemleri.ResolveBarcode;
using FurpaMerkezApi.WebApi.Security;
using Microsoft.AspNetCore.Mvc;

namespace FurpaMerkezApi.WebApi.Errors;

public sealed record ResolvedClientError(
    int StatusCode,
    string Title,
    string Detail,
    string ErrorCode,
    bool? Retryable = null,
    Guid? RelatedClientRequestId = null,
    bool IncludeSafeWriteRecoveryContract = false);

public static class ClientErrorCodes
{
    public const string ValidationError = "VALIDATION_ERROR";
    public const string ValidationRequired = "VALIDATION_REQUIRED";
    public const string ValidationRange = "VALIDATION_RANGE";
    public const string ValidationMaxLength = "VALIDATION_MAX_LENGTH";
    public const string ValidationFormat = "VALIDATION_FORMAT";
    public const string ValidationDateRange = "VALIDATION_DATE_RANGE";
    public const string WarehouseConflict = "WAREHOUSE_CONFLICT";
    public const string OrderQuantityExceeded = "ORDER_QUANTITY_EXCEEDED";
    public const string CompanyProductCompatibilityError = "COMPANY_PRODUCT_COMPATIBILITY_ERROR";
    public const string CompanyProductAvailabilityError = "COMPANY_PRODUCT_AVAILABILITY_ERROR";
    public const string CompanyReceivingWarehouseRouteError = "COMPANY_RECEIVING_WAREHOUSE_ROUTE_ERROR";
    public const string Unauthorized = "UNAUTHORIZED";
    public const string Forbidden = "FORBIDDEN";
    public const string ResourceNotFound = "RESOURCE_NOT_FOUND";
    public const string FileNotFound = "FILE_NOT_FOUND";
    public const string OperationConflict = "OPERATION_CONFLICT";
    public const string DuplicateRecord = "DUPLICATE_RECORD";
    public const string DocumentAlreadyClosed = "DOCUMENT_ALREADY_CLOSED";
    public const string DocumentAlreadySent = "DOCUMENT_ALREADY_SENT";
    public const string EDespatchInProgress = "EDESPATCH_IN_PROGRESS";
    public const string EDespatchVerificationPending = "EDESPATCH_VERIFICATION_PENDING";
    public const string ManualReviewRequired = "MANUAL_REVIEW_REQUIRED";
    public const string RecordArchived = "RECORD_ARCHIVED";
    public const string AccountingUnbalanced = "ACCOUNTING_UNBALANCED";
    public const string AccountingEmpty = "ACCOUNTING_EMPTY";
    public const string DatabaseUnavailable = "DATABASE_UNAVAILABLE";
    public const string DatabaseTransientFailure = "DATABASE_TRANSIENT_FAILURE";
    public const string UpstreamCommunicationError = "UPSTREAM_COMMUNICATION_ERROR";
    public const string UpstreamTimeout = "UPSTREAM_TIMEOUT";
    public const string BarcodeResolutionTimeout = "BARCODE_RESOLUTION_TIMEOUT";
    public const string InternalServerError = "INTERNAL_SERVER_ERROR";
}

public static partial class ClientErrorMessageResolver
{
    public const int MaxDetailSummaryItems = 4;

    private static readonly Dictionary<string, string> FieldLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["acceptor"] = "Kontrol Eden",
        ["amount"] = "Tutar",
        ["approvedkgpercase"] = "Onaylı KG/Kasa",
        ["barcode"] = "Barkod",
        ["barcodes"] = "Barkodlar",
        ["branch"] = "Şube",
        ["branchno"] = "Şube No",
        ["casecount"] = "Kasa Sayısı",
        ["cashno"] = "Kasa No",
        ["cashregisterno"] = "Kasa No",
        ["clientrequestid"] = "İstek Kimliği",
        ["code"] = "Kod",
        ["count"] = "Adet",
        ["creator"] = "Tespit Eden",
        ["customercode"] = "Cari Kod",
        ["date"] = "Tarih",
        ["deliverer"] = "Teslim Eden",
        ["deliverydate"] = "Teslim Tarihi",
        ["description"] = "Açıklama",
        ["description1"] = "Açıklama 1",
        ["description2"] = "Açıklama 2",
        ["details"] = "Satır",
        ["documentdate"] = "Belge Tarihi",
        ["documentno"] = "Belge No",
        ["documentorderno"] = "Belge Sıra No",
        ["documentserie"] = "Belge Seri",
        ["driverid"] = "Şoför",
        ["drivernamesurname"] = "Şoför Adı Soyadı",
        ["drivertckn"] = "Şoför TCKN",
        ["email"] = "E-posta",
        ["enddate"] = "Bitiş Tarihi",
        ["id"] = "Kayıt Kimliği",
        ["items"] = "Satır",
        ["lines"] = "Satır",
        ["lotno"] = "Lot No",
        ["modelkodu"] = "Model Kodu",
        ["movementdate"] = "Hareket Tarihi",
        ["name"] = "Ad",
        ["orderguid"] = "Sipariş Satırı",
        ["orderlines"] = "Satır",
        ["packagecode"] = "Model Kodu",
        ["partycode"] = "Parti Kodu",
        ["password"] = "Şifre",
        ["plaque"] = "Plaka",
        ["platenumber"] = "Plaka",
        ["price"] = "Fiyat",
        ["pricelistno"] = "Fiyat Listesi No",
        ["products"] = "Satır",
        ["projectcode"] = "Proje Kodu",
        ["quantity"] = "Miktar",
        ["reason"] = "Açıklama",
        ["receiver"] = "Teslim Alan",
        ["requestedcasecount"] = "Talep Kasa Sayısı",
        ["satirlar"] = "Satır",
        ["sourcewarehouseno"] = "Kaynak Depo",
        ["startdate"] = "Başlangıç Tarihi",
        ["stockcode"] = "Stok Kodu",
        ["targetwarehouseno"] = "Hedef Depo",
        ["tckn"] = "TCKN",
        ["terminalno"] = "Terminal No",
        ["title"] = "Başlık",
        ["totalamount"] = "Toplam Tutar",
        ["totalquantity"] = "Toplam Miktar",
        ["unitno"] = "Birim",
        ["unitpointer"] = "Birim",
        ["unitprice"] = "Birim Fiyat",
        ["username"] = "Kullanıcı Adı",
        ["warehouseno"] = "Depo No",
        ["warehouseorderlineguid"] = "Sipariş Satırı"
    };

    private static readonly string[] TechnicalOrSensitiveMarkers =
    [
        "execution strategy",
        "user-initiated transaction",
        "null reference",
        "nullreferenceexception",
        "object reference not set",
        "null check operator",
        "null value",
        "stack trace",
        "--- end of stack trace",
        ".cs:line ",
        "sqlexception",
        "sql server",
        "mssql",
        "duplicate key",
        "primary key",
        "foreign key",
        "unique index",
        "unique constraint",
        "check constraint",
        "deadlock",
        "incorrect syntax",
        "invalid column name",
        "invalid object name",
        "timeout expired",
        "command timeout",
        "entity framework",
        "dbupdate",
        "sequence contains",
        "argumentnullexception",
        "invalidcastexception",
        "connection string",
        "connectionstring",
        "socketexception",
        "clientexception",
        "httprequestexception",
        "endpoint configuration",
        "password configuration",
        "username configuration",
        "is not configured",
        "are not configured",
        "wcf operation",
        "could not find file",
        "could not find a part of the path",
        "internal-host",
        "appsettings",
        "jwt:secretkey",
        "unexpected error"
    ];

    // Kept aligned with older terminal APK client filters so API responses never trigger
    // generic client-side message masking on deployed devices.
    private static readonly string[] OldClientBlockedEnglishMarkers =
    [
        " is required",
        " was not found",
        " must be ",
        " can not ",
        " cannot ",
        " could not ",
        " does not ",
        " did not ",
        " already exists",
        " at least ",
        " invalid ",
        " is invalid",
        "invalid or expired",
        " failed",
        "unexpected error",
        "execution strategy",
        "user-initiated transaction",
        "null check operator",
        "null reference",
        "stack trace",
        "socketexception",
        "clientexception",
        "expired",
        "unauthorized",
        "forbidden",
        "duplicate key"
    ];

    private static readonly string[] SafeTurkishIndicators =
    [
        "ç", "ğ", "ı", "ö", "ş", "ü",
        " gecersiz", " zorunlu", " bulunamad", " olamaz", " olmali", " gerekir",
        " kayit", " evrak", " siparis", " sevk", " depo", " satir", " miktar",
        " stok", " barkod", " cari", " tarih", " belge", " kasa", " sube",
        " islem", " kullanil", " kapatil", " gonderil", " yetki", " oturum",
        " azami", " en az", " en fazla", " eslesm", " uyusm", " tanimli",
        " reddedil", " durdurul", " tamamlanamad", " iptal", " beklen", " degil",
        " mevcut", " ayni", " farkli", " eksik", " hatali", " giril", " secin",
        " kontrol", " tekrar", " yenile", " dosya", " klasor", " urun", " fiyat"
    ];

    public static string GetTitle(int statusCode) =>
        statusCode switch
        {
            StatusCodes.Status400BadRequest => "Gecersiz istek",
            StatusCodes.Status401Unauthorized => "Oturum gecersiz",
            StatusCodes.Status403Forbidden => "Yetki yetersiz",
            StatusCodes.Status404NotFound => "Kayit bulunamadi",
            StatusCodes.Status409Conflict => "Islem cakismasi",
            StatusCodes.Status502BadGateway => "Dis servis hatasi",
            StatusCodes.Status503ServiceUnavailable => "Servis gecici olarak kullanilamiyor",
            StatusCodes.Status504GatewayTimeout => "Islem zaman asimina ugradi",
            _ => "Sunucu hatasi"
        };

    public static string GetFallbackDetail(int statusCode) =>
        statusCode switch
        {
            StatusCodes.Status400BadRequest =>
                "Gonderilen bilgiler gecersiz. Eksik veya hatali alanlari kontrol edin.",
            StatusCodes.Status401Unauthorized =>
                "Oturumunuz gecersiz veya suresi dolmus. Lutfen tekrar giris yapin.",
            StatusCodes.Status403Forbidden =>
                "Bu islemi yapmak icin yetkiniz bulunmuyor.",
            StatusCodes.Status404NotFound =>
                "Aradiginiz kayit bulunamadi. Listeyi yenileyip tekrar kontrol edin.",
            StatusCodes.Status409Conflict =>
                "Islem mevcut bir kayitla veya devam eden baska bir islemle cakisti. Ekrani yenileyip tekrar kontrol edin.",
            StatusCodes.Status502BadGateway =>
                "Bagli dis servisten gecerli yanit alinamadi. Lutfen kisa bir sure sonra tekrar deneyin.",
            StatusCodes.Status503ServiceUnavailable =>
                "Sunucu veya veritabani gecici olarak kullanilamiyor. Lutfen kisa bir sure sonra tekrar deneyin.",
            StatusCodes.Status504GatewayTimeout =>
                "Islem zamaninda tamamlanamadi. Lutfen kisa bir sure sonra tekrar deneyin.",
            _ =>
                "Islem sirasinda beklenmeyen bir hata olustu. Lutfen tekrar deneyin; sorun surerse destek kodunu yetkiliye iletin."
        };

    public static void ApplyValidationProblemDetails(
        ValidationProblemDetails problemDetails,
        string requestPath,
        string? correlationId)
    {
        problemDetails.Status = StatusCodes.Status400BadRequest;
        problemDetails.Title = GetTitle(StatusCodes.Status400BadRequest);
        problemDetails.Instance = requestPath;

        var summaryMessages = new List<string>();
        var seenMessages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var field in problemDetails.Errors.Keys.ToArray())
        {
            var localizedMessages = problemDetails.Errors[field]
                .Select(message => LocalizeModelValidationMessage(field, message))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (localizedMessages.Length == 0)
            {
                localizedMessages = [LocalizeModelValidationMessage(field, string.Empty)];
            }

            problemDetails.Errors[field] = localizedMessages;

            foreach (var localized in localizedMessages)
            {
                if (seenMessages.Add(localized))
                {
                    summaryMessages.Add(localized);
                }
            }
        }

        problemDetails.Detail = BuildValidationSummary(summaryMessages);
        problemDetails.Extensions["errorCode"] = ClientErrorCodes.ValidationError;

        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            problemDetails.Extensions["correlationId"] = correlationId;
        }
    }

    public static string BuildValidationSummary(IReadOnlyList<string> messages)
    {
        if (messages.Count == 0)
        {
            return "Eksik veya hatali alanlari kontrol edip yeniden deneyin.";
        }

        if (messages.Count <= MaxDetailSummaryItems)
        {
            return string.Join(" ", messages);
        }

        var visible = string.Join(" ", messages.Take(MaxDetailSummaryItems));
        var remaining = messages.Count - MaxDetailSummaryItems;
        return $"{visible} (+{remaining} hata)";
    }

    public static string FormatFieldPath(string? field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return "İstek";
        }

        var normalized = field.Trim();
        if (normalized.StartsWith("$.", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }
        else if (normalized == "$")
        {
            return "İstek";
        }

        var segments = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return "İstek";
        }

        var formattedParts = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            var indexedMatch = IndexedSegmentRegex().Match(segment);
            if (indexedMatch.Success)
            {
                var collectionName = indexedMatch.Groups["name"].Value;
                if (int.TryParse(indexedMatch.Groups["index"].Value, out var zeroBasedIndex) && zeroBasedIndex >= 0)
                {
                    var collectionLabel = TranslateFieldSegment(collectionName);
                    formattedParts.Add($"{collectionLabel} {zeroBasedIndex + 1}");
                    continue;
                }
            }

            if (string.Equals(segment, "request", StringComparison.OrdinalIgnoreCase) && segments.Length > 1)
            {
                continue;
            }

            formattedParts.Add(TranslateFieldSegment(segment));
        }

        return formattedParts.Count == 0 ? "İstek" : string.Join(" - ", formattedParts);
    }

    public static string LocalizeModelValidationMessage(string? field, string? rawMessage)
    {
        var fieldLabel = FormatFieldPath(field);
        var trimmed = rawMessage?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return $"{fieldLabel} alanı geçersiz.";
        }

        if (ContainsTechnicalOrSensitiveDetails(trimmed))
        {
            return $"{fieldLabel} alanı geçersiz.";
        }

        var lower = trimmed.ToLowerInvariant();

        if (lower.Contains("a non-empty request body is required") ||
            lower.Contains("input was not valid"))
        {
            return "İstek gövdesi boş veya geçersiz.";
        }

        if (lower.Contains(" is required") ||
            lower.Contains("the value '' is invalid") ||
            lower.Contains("missing required properties"))
        {
            return $"{fieldLabel} alanı zorunludur.";
        }

        var rangeMatch = RangeBetweenRegex().Match(trimmed);
        if (rangeMatch.Success)
        {
            var min = rangeMatch.Groups["min"].Value;
            var max = rangeMatch.Groups["max"].Value;
            if (min == "1" && max == int.MaxValue.ToString())
            {
                return $"{fieldLabel} sıfırdan büyük olmalıdır.";
            }

            return $"{fieldLabel} {min} ile {max} arasında olmalıdır.";
        }

        var minMaxLenMatch = MinMaxLengthRegex().Match(trimmed);
        if (minMaxLenMatch.Success)
        {
            return $"{fieldLabel} en az {minMaxLenMatch.Groups["min"].Value}, en fazla {minMaxLenMatch.Groups["max"].Value} karakter olmalıdır.";
        }

        var maxLenMatch = MaxLengthRegex().Match(trimmed);
        if (maxLenMatch.Success)
        {
            return $"{fieldLabel} en fazla {maxLenMatch.Groups["max"].Value} karakter olmalıdır.";
        }

        var minLenMatch = MinLengthRegex().Match(trimmed);
        if (minLenMatch.Success)
        {
            return $"{fieldLabel} en az {minLenMatch.Groups["min"].Value} karakter olmalıdır.";
        }

        if (lower.Contains("not a valid e-mail address") || lower.Contains("not a valid email"))
        {
            return $"{fieldLabel} geçerli bir e-posta adresi olmalıdır.";
        }

        if (lower.Contains("must match the regular expression"))
        {
            return $"{fieldLabel} geçerli biçimde değildir.";
        }

        if (lower.Contains("must be greater than zero"))
        {
            return $"{fieldLabel} sıfırdan büyük olmalıdır.";
        }

        if (lower.Contains("can not be negative") || lower.Contains("cannot be negative") || lower.Contains("non-negative"))
        {
            return $"{fieldLabel} negatif olamaz.";
        }

        if (lower.Contains("could not be converted") ||
            lower.Contains("is not valid for") ||
            lower.Contains("invalid value") ||
            lower.Contains("invalid start of a value") ||
            lower.Contains("error converting value") ||
            lower.Contains("expected depth") ||
            lower.Contains("not valid json"))
        {
            return $"{fieldLabel} alanı beklenen biçimde değil.";
        }

        if (IsSafeTurkishBusinessMessage(trimmed))
        {
            return EnsureFieldPrefixIfMissing(fieldLabel, trimmed);
        }

        return $"{fieldLabel} alanı geçersiz.";
    }

    public static ResolvedClientError ResolveException(Exception exception)
    {
        return exception switch
        {
            UyumsoftPdfServiceException => new ResolvedClientError(
                StatusCodes.Status502BadGateway,
                GetTitle(StatusCodes.Status502BadGateway),
                UyumsoftPdfServiceException.ClientMessage,
                ClientErrorCodes.UpstreamCommunicationError),

            CompanyProductCompatibilityException compatibility => new ResolvedClientError(
                StatusCodes.Status400BadRequest,
                GetTitle(StatusCodes.Status400BadRequest),
                EnsureSafeMessage(StatusCodes.Status400BadRequest, compatibility.Message),
                ClientErrorCodes.CompanyProductCompatibilityError),

            CompanyProductAvailabilityException availability => new ResolvedClientError(
                StatusCodes.Status400BadRequest,
                GetTitle(StatusCodes.Status400BadRequest),
                EnsureSafeMessage(StatusCodes.Status400BadRequest, availability.Message),
                ClientErrorCodes.CompanyProductAvailabilityError),

            CompanyReceivingWarehouseRouteException route => new ResolvedClientError(
                StatusCodes.Status400BadRequest,
                GetTitle(StatusCodes.Status400BadRequest),
                EnsureSafeMessage(StatusCodes.Status400BadRequest, route.Message),
                ClientErrorCodes.CompanyReceivingWarehouseRouteError),

            OperationConflictException conflict => ResolveOperationConflict(conflict),

            ArgumentException argument => ResolveArgumentException(argument),

            UnauthorizedAccessException unauthorized => ResolveAuthException(
                StatusCodes.Status401Unauthorized,
                ClientErrorCodes.Unauthorized,
                unauthorized.Message),

            ForbiddenAccessException forbidden => ResolveAuthException(
                StatusCodes.Status403Forbidden,
                ClientErrorCodes.Forbidden,
                forbidden.Message),

            KeyNotFoundException notFound => ResolveNotFoundException(notFound),

            FileNotFoundException => new ResolvedClientError(
                StatusCodes.Status404NotFound,
                GetTitle(StatusCodes.Status404NotFound),
                "İstenen dosya bulunamadı.",
                ClientErrorCodes.FileNotFound),

            DirectoryNotFoundException => new ResolvedClientError(
                StatusCodes.Status404NotFound,
                GetTitle(StatusCodes.Status404NotFound),
                "İstenen klasör bulunamadı.",
                ClientErrorCodes.FileNotFound),

            InvalidOperationException invalidOperation => ResolveInvalidOperationException(invalidOperation),

            BarcodeResolutionTimeoutException barcodeTimeout => new ResolvedClientError(
                StatusCodes.Status504GatewayTimeout,
                GetTitle(StatusCodes.Status504GatewayTimeout),
                EnsureSafeMessage(StatusCodes.Status504GatewayTimeout, barcodeTimeout.Message),
                ClientErrorCodes.BarcodeResolutionTimeout),

            _ => new ResolvedClientError(
                StatusCodes.Status500InternalServerError,
                GetTitle(StatusCodes.Status500InternalServerError),
                GetFallbackDetail(StatusCodes.Status500InternalServerError),
                ClientErrorCodes.InternalServerError)
        };
    }

    public static ResolvedClientError CreateDatabaseConnectivityError() => new(
        StatusCodes.Status503ServiceUnavailable,
        GetTitle(StatusCodes.Status503ServiceUnavailable),
        "Veritabani servisine gecici olarak ulasilamiyor. Lutfen kisa bir sure sonra tekrar deneyin.",
        ClientErrorCodes.DatabaseUnavailable);

    public static ResolvedClientError CreateTransientDatabaseError() => new(
        StatusCodes.Status503ServiceUnavailable,
        GetTitle(StatusCodes.Status503ServiceUnavailable),
        "Veritabani islemi gecici bir cakisma nedeniyle tamamlanamadi. Kayit yeniden denenebilir.",
        ClientErrorCodes.DatabaseTransientFailure,
        Retryable: true);

    public static ResolvedClientError CreateUpstreamCommunicationError() => new(
        StatusCodes.Status502BadGateway,
        GetTitle(StatusCodes.Status502BadGateway),
        GetFallbackDetail(StatusCodes.Status502BadGateway),
        ClientErrorCodes.UpstreamCommunicationError);

    public static ResolvedClientError CreateUpstreamTimeoutError() => new(
        StatusCodes.Status504GatewayTimeout,
        GetTitle(StatusCodes.Status504GatewayTimeout),
        GetFallbackDetail(StatusCodes.Status504GatewayTimeout),
        ClientErrorCodes.UpstreamTimeout);

    public static bool ContainsTechnicalOrSensitiveDetails(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (ContainsFilePath(text))
        {
            return true;
        }

        var normalized = text.ToLowerInvariant();
        return TechnicalOrSensitiveMarkers.Any(normalized.Contains);
    }

    public static bool ContainsOldClientBlockedEnglishMarker(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = text.ToLowerInvariant();
        return OldClientBlockedEnglishMarkers.Any(normalized.Contains);
    }

    public static bool ContainsFilePath(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return UncPathRegex().IsMatch(text) ||
               WindowsDrivePathRegex().IsMatch(text) ||
               UnixSystemPathRegex().IsMatch(text);
    }

    public static bool IsSafeTurkishBusinessMessage(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.Length > 600 ||
            ContainsTechnicalOrSensitiveDetails(trimmed) ||
            ContainsOldClientBlockedEnglishMarker(trimmed))
        {
            return false;
        }

        var padded = $" {trimmed.ToLowerInvariant()} ";
        return SafeTurkishIndicators.Any(padded.Contains);
    }

    private static ResolvedClientError ResolveOperationConflict(OperationConflictException conflict)
    {
        var resolved = OperationConflictMessages.Resolve(conflict.ErrorCode, conflict.Message)
            ?? conflict.Message;
        var detail = EnsureSafeMessage(StatusCodes.Status409Conflict, resolved);

        return new ResolvedClientError(
            StatusCodes.Status409Conflict,
            GetTitle(StatusCodes.Status409Conflict),
            detail,
            conflict.ErrorCode,
            conflict.Retryable,
            conflict.RelatedClientRequestId,
            IncludeSafeWriteRecoveryContract: true);
    }

    private static ResolvedClientError ResolveArgumentException(ArgumentException exception)
    {
        var raw = StripParameterSuffix(exception.Message);

        if (ContainsTechnicalOrSensitiveDetails(raw))
        {
            return new ResolvedClientError(
                StatusCodes.Status400BadRequest,
                GetTitle(StatusCodes.Status400BadRequest),
                GetFallbackDetail(StatusCodes.Status400BadRequest),
                ClientErrorCodes.ValidationError);
        }

        if (TryTranslateKnownArgumentError(raw, out var translated, out var errorCode))
        {
            return new ResolvedClientError(
                StatusCodes.Status400BadRequest,
                GetTitle(StatusCodes.Status400BadRequest),
                translated,
                errorCode);
        }

        if (IsSafeTurkishBusinessMessage(raw))
        {
            return new ResolvedClientError(
                StatusCodes.Status400BadRequest,
                GetTitle(StatusCodes.Status400BadRequest),
                raw,
                ClientErrorCodes.ValidationError);
        }

        return new ResolvedClientError(
            StatusCodes.Status400BadRequest,
            GetTitle(StatusCodes.Status400BadRequest),
            GetFallbackDetail(StatusCodes.Status400BadRequest),
            ClientErrorCodes.ValidationError);
    }

    private static ResolvedClientError ResolveInvalidOperationException(InvalidOperationException exception)
    {
        var raw = exception.Message?.Trim() ?? string.Empty;

        if (IsUyumsoftDeadlockMessage(raw))
        {
            return new ResolvedClientError(
                StatusCodes.Status409Conflict,
                GetTitle(StatusCodes.Status409Conflict),
                "Uyumsoft sunucusunda anlık yoğunluk/kilitlenme oluştu. Yeni e-irsaliye kaydedilmedi; birkaç saniye sonra tekrar gönderin.",
                ClientErrorCodes.OperationConflict,
                Retryable: true);
        }

        if (ContainsTechnicalOrSensitiveDetails(raw))
        {
            return new ResolvedClientError(
                StatusCodes.Status409Conflict,
                GetTitle(StatusCodes.Status409Conflict),
                GetFallbackDetail(StatusCodes.Status409Conflict),
                ClientErrorCodes.OperationConflict);
        }

        if (TryTranslateKnownConflictError(raw, out var translated, out var errorCode))
        {
            return new ResolvedClientError(
                StatusCodes.Status409Conflict,
                GetTitle(StatusCodes.Status409Conflict),
                translated,
                errorCode);
        }

        if (IsSafeTurkishBusinessMessage(raw))
        {
            return new ResolvedClientError(
                StatusCodes.Status409Conflict,
                GetTitle(StatusCodes.Status409Conflict),
                raw,
                ClientErrorCodes.OperationConflict);
        }

        return new ResolvedClientError(
            StatusCodes.Status409Conflict,
            GetTitle(StatusCodes.Status409Conflict),
            GetFallbackDetail(StatusCodes.Status409Conflict),
            ClientErrorCodes.OperationConflict);
    }

    private static ResolvedClientError ResolveNotFoundException(KeyNotFoundException exception)
    {
        var raw = exception.Message?.Trim() ?? string.Empty;

        if (!ContainsTechnicalOrSensitiveDetails(raw) &&
            TryTranslateKnownNotFoundError(raw, out var translated))
        {
            return new ResolvedClientError(
                StatusCodes.Status404NotFound,
                GetTitle(StatusCodes.Status404NotFound),
                translated,
                ClientErrorCodes.ResourceNotFound);
        }

        if (IsSafeTurkishBusinessMessage(raw))
        {
            return new ResolvedClientError(
                StatusCodes.Status404NotFound,
                GetTitle(StatusCodes.Status404NotFound),
                raw,
                ClientErrorCodes.ResourceNotFound);
        }

        return new ResolvedClientError(
            StatusCodes.Status404NotFound,
            GetTitle(StatusCodes.Status404NotFound),
            GetFallbackDetail(StatusCodes.Status404NotFound),
            ClientErrorCodes.ResourceNotFound);
    }

    private static ResolvedClientError ResolveAuthException(int statusCode, string errorCode, string? rawMessage)
    {
        var detail = IsSafeTurkishBusinessMessage(rawMessage)
            ? rawMessage!.Trim()
            : GetFallbackDetail(statusCode);

        return new ResolvedClientError(
            statusCode,
            GetTitle(statusCode),
            detail,
            errorCode);
    }

    private static bool TryTranslateKnownArgumentError(string raw, out string message, out string errorCode)
    {
        var lower = raw.ToLowerInvariant();

        if (lower.Contains("end date can not be earlier than start date") ||
            lower.Contains("end date cannot be earlier than start date"))
        {
            message = "Bitiş tarihi başlangıç tarihinden önce olamaz.";
            errorCode = ClientErrorCodes.ValidationDateRange;
            return true;
        }

        if (lower.Contains("start date can not be later than end date") ||
            lower.Contains("start date cannot be later than end date"))
        {
            message = "Başlangıç tarihi bitiş tarihinden sonra olamaz.";
            errorCode = ClientErrorCodes.ValidationDateRange;
            return true;
        }

        if (lower.Contains("date range") && (lower.Contains("exceed") || lower.Contains("maximum") || lower.Contains("days")))
        {
            message = "Seçilen tarih aralığı izin verilen sınırı aşıyor.";
            errorCode = ClientErrorCodes.ValidationDateRange;
            return true;
        }

        if (lower.Contains("source warehouse and target warehouse") && lower.Contains("same"))
        {
            message = "Kaynak depo ve hedef depo aynı olamaz.";
            errorCode = ClientErrorCodes.WarehouseConflict;
            return true;
        }

        if (lower.Contains("exceeds remaining") || lower.Contains("greater than remaining"))
        {
            message = "Girilen miktar kalan sipariş miktarını aşıyor.";
            errorCode = ClientErrorCodes.OrderQuantityExceeded;
            return true;
        }

        if (lower.StartsWith("at least one ", StringComparison.Ordinal))
        {
            message = lower.Contains("line")
                ? "En az bir satır girilmelidir."
                : "En az bir geçerli alan veya kayıt girilmelidir.";
            errorCode = ClientErrorCodes.ValidationRequired;
            return true;
        }

        var emptyMatch = SubjectEmptyRegex().Match(raw);
        if (emptyMatch.Success)
        {
            var label = FormatSubjectLabel(emptyMatch.Groups["subject"].Value);
            message = BuildRequiredMessage(label);
            errorCode = ClientErrorCodes.ValidationRequired;
            return true;
        }

        var requiredMatch = SubjectRequiredRegex().Match(raw);
        if (requiredMatch.Success)
        {
            var label = FormatSubjectLabel(requiredMatch.Groups["subject"].Value);
            message = BuildRequiredMessage(label);
            errorCode = ClientErrorCodes.ValidationRequired;
            return true;
        }

        var betweenMatch = SubjectBetweenRegex().Match(raw);
        if (betweenMatch.Success)
        {
            var label = FormatSubjectLabel(betweenMatch.Groups["subject"].Value);
            message = $"{label} {betweenMatch.Groups["min"].Value} ile {betweenMatch.Groups["max"].Value} arasında olmalıdır.";
            errorCode = ClientErrorCodes.ValidationRange;
            return true;
        }

        var greaterThanZeroMatch = SubjectGreaterThanZeroRegex().Match(raw);
        if (greaterThanZeroMatch.Success)
        {
            var label = FormatSubjectLabel(greaterThanZeroMatch.Groups["subject"].Value);
            message = $"{label} sıfırdan büyük olmalıdır.";
            errorCode = ClientErrorCodes.ValidationRange;
            return true;
        }

        var nonNegativeMatch = SubjectNonNegativeRegex().Match(raw);
        if (nonNegativeMatch.Success || lower.Contains("amounts can not be negative") || lower.Contains("amounts cannot be negative"))
        {
            var subject = nonNegativeMatch.Success ? nonNegativeMatch.Groups["subject"].Value : "Amount";
            var label = FormatSubjectLabel(subject);
            message = $"{label} negatif olamaz.";
            errorCode = ClientErrorCodes.ValidationRange;
            return true;
        }

        var maxCharsMatch = SubjectMaxCharsRegex().Match(raw);
        if (maxCharsMatch.Success)
        {
            var label = FormatSubjectLabel(maxCharsMatch.Groups["subject"].Value);
            message = $"{label} en fazla {maxCharsMatch.Groups["max"].Value} karakter olmalıdır.";
            errorCode = ClientErrorCodes.ValidationMaxLength;
            return true;
        }

        var minCharsMatch = SubjectMinCharsRegex().Match(raw);
        if (minCharsMatch.Success)
        {
            var label = FormatSubjectLabel(minCharsMatch.Groups["subject"].Value);
            message = $"{label} en az {minCharsMatch.Groups["min"].Value} karakter olmalıdır.";
            errorCode = ClientErrorCodes.ValidationRange;
            return true;
        }

        var exactDigitsMatch = SubjectExactDigitsRegex().Match(raw);
        if (exactDigitsMatch.Success)
        {
            var label = FormatSubjectLabel(exactDigitsMatch.Groups["subject"].Value);
            message = $"{label} {exactDigitsMatch.Groups["count"].Value} haneli olmalıdır.";
            errorCode = ClientErrorCodes.ValidationFormat;
            return true;
        }

        var validIntMatch = SubjectValidIntegerRegex().Match(raw);
        if (validIntMatch.Success)
        {
            var label = FormatSubjectLabel(validIntMatch.Groups["subject"].Value);
            message = $"{label} geçerli bir tam sayı olmalıdır.";
            errorCode = ClientErrorCodes.ValidationFormat;
            return true;
        }

        var invalidMatch = SubjectInvalidRegex().Match(raw);
        if (invalidMatch.Success)
        {
            var label = FormatSubjectLabel(invalidMatch.Groups["subject"].Value);
            message = $"{label} geçersizdir.";
            errorCode = ClientErrorCodes.ValidationFormat;
            return true;
        }

        message = string.Empty;
        errorCode = ClientErrorCodes.ValidationError;
        return false;
    }

    private static bool IsUyumsoftDeadlockMessage(string raw) =>
        raw.Contains("10003", StringComparison.OrdinalIgnoreCase) &&
        (raw.Contains("deadlock", StringComparison.OrdinalIgnoreCase) ||
         raw.Contains("rerun the transaction", StringComparison.OrdinalIgnoreCase));

    private static bool TryTranslateKnownConflictError(string raw, out string message, out string errorCode)
    {
        var lower = raw.ToLowerInvariant();

        if (lower.Contains("e-despatch is already being processed"))
        {
            message = "Bu e-irsaliye işlemi şu anda devam ediyor. Ekranı yenileyip durumu kontrol edin; tekrar göndermeyin.";
            errorCode = ClientErrorCodes.EDespatchInProgress;
            return true;
        }

        if (lower.Contains("uyumsoft submission result is being verified"))
        {
            message = "E-irsaliye gönderim sonucu doğrulanıyor. Yeni e-irsaliye gönderilmedi; kısa süre sonra kontrol edin.";
            errorCode = ClientErrorCodes.EDespatchVerificationPending;
            return true;
        }

        if (lower.Contains("awaiting manual review"))
        {
            message = "Yetkili incelemesi bekleyen kayıt otomatik tamamlanamaz.";
            errorCode = ClientErrorCodes.ManualReviewRequired;
            return true;
        }

        if (lower.Contains("archived announcement"))
        {
            message = "Arşivlenmiş duyuru güncellenemez.";
            errorCode = ClientErrorCodes.RecordArchived;
            return true;
        }

        if (lower.Contains("accounting slip lines are not balanced"))
        {
            message = "Muhasebe fişi borç ve alacak toplamları eşit değil.";
            errorCode = ClientErrorCodes.AccountingUnbalanced;
            return true;
        }

        if (lower.Contains("accounting slip has no lines"))
        {
            message = "Muhasebe fişinde satır bulunmuyor.";
            errorCode = ClientErrorCodes.AccountingEmpty;
            return true;
        }

        if (lower.Contains("already exists"))
        {
            message = "Aynı bilgilere sahip bir kayıt zaten mevcut.";
            errorCode = ClientErrorCodes.DuplicateRecord;
            return true;
        }

        if (lower.Contains("already been sent") || lower.Contains("already sent"))
        {
            message = "Bu evrak daha önce gönderilmiş. Ekranı yenileyip kontrol edin.";
            errorCode = ClientErrorCodes.DocumentAlreadySent;
            return true;
        }

        if (lower.Contains("already closed") || lower.Contains("already been accepted") || lower.Contains("is already closed"))
        {
            message = "İlgili belge veya satır daha önce kapatılmış. Listeyi yenileyip kontrol edin.";
            errorCode = ClientErrorCodes.DocumentAlreadyClosed;
            return true;
        }

        message = string.Empty;
        errorCode = ClientErrorCodes.OperationConflict;
        return false;
    }

    private static bool TryTranslateKnownNotFoundError(string raw, out string message)
    {
        var lower = raw.ToLowerInvariant();
        if (!lower.Contains("was not found") && !lower.Contains("were not found"))
        {
            message = string.Empty;
            return false;
        }

        if (lower.Contains("company order line"))
        {
            message = "Bağlı firma sipariş satırı bulunamadı.";
            return true;
        }

        if (lower.Contains("company order"))
        {
            message = "Firma siparişi bulunamadı.";
            return true;
        }

        if (lower.Contains("warehouse order"))
        {
            message = "Depo siparişi bulunamadı.";
            return true;
        }

        if (lower.Contains("banknote track"))
        {
            message = "Nakit takip kaydı bulunamadı.";
            return true;
        }

        if (lower.Contains("acceptance record"))
        {
            message = "Mal kabul kaydı bulunamadı.";
            return true;
        }

        if (lower.Contains("cash register") || lower.Contains("cash summary") || lower.Contains("cash turnover"))
        {
            message = "Kasa kaydı bulunamadı.";
            return true;
        }

        if (lower.Contains("customer"))
        {
            message = "Cari kaydı bulunamadı.";
            return true;
        }

        if (lower.Contains("stock") || lower.Contains("product"))
        {
            message = "Stok kaydı bulunamadı.";
            return true;
        }

        if (lower.Contains("warehouse") || lower.Contains("branch"))
        {
            message = "Depo veya şube kaydı bulunamadı.";
            return true;
        }

        if (lower.Contains("announcement"))
        {
            message = "Duyuru kaydı bulunamadı.";
            return true;
        }

        message = "Aranan kayıt bulunamadı. Listeyi yenileyip tekrar kontrol edin.";
        return true;
    }

    private static string EnsureSafeMessage(int statusCode, string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) ||
            ContainsTechnicalOrSensitiveDetails(candidate) ||
            ContainsOldClientBlockedEnglishMarker(candidate))
        {
            return GetFallbackDetail(statusCode);
        }

        return candidate.Trim();
    }

    private static string TranslateFieldSegment(string segment)
    {
        var trimmed = segment.Trim();
        if (FieldLabels.TryGetValue(trimmed, out var direct))
        {
            return direct;
        }

        var compact = trimmed.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (FieldLabels.TryGetValue(compact, out var compactMatch))
        {
            return compactMatch;
        }

        return trimmed;
    }

    private static string FormatSubjectLabel(string rawSubject)
    {
        var cleaned = rawSubject.Trim();
        if (cleaned.EndsWith(" query parameter", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^" query parameter".Length].Trim();
        }
        else if (cleaned.EndsWith(" parameter", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^" parameter".Length].Trim();
        }

        if (cleaned.Contains('.') || cleaned.Contains('['))
        {
            return FormatFieldPath(cleaned);
        }

        var translated = TranslateFieldSegment(cleaned);
        if (!string.Equals(translated, cleaned, StringComparison.Ordinal))
        {
            return translated;
        }

        return cleaned.ToLowerInvariant() switch
        {
            "line quantity" => "Satır miktarı",
            "warehouse no" => "Depo No",
            "source warehouse no" => "Kaynak Depo",
            "target warehouse no" => "Hedef Depo",
            "stock code" => "Stok Kodu",
            "customer code" => "Cari Kod",
            "document serie" => "Belge Seri",
            "document order no" => "Belge Sıra No",
            "document no" => "Belge No",
            "start date" => "Başlangıç Tarihi",
            "end date" => "Bitiş Tarihi",
            "tckn" => "TCKN",
            "value" => "Değer",
            "user id" => "Kullanıcı kimliği",
            "role id" => "Rol kimliği",
            "permission id" => "Yetki kimliği",
            "permission code" => "Yetki kodu",
            "client type" => "İstemci tipi",
            "document key" => "Evrak anahtarı",
            "refresh token" => "Yenileme anahtarı",
            "new password" => "Yeni şifre",
            "average window days" => "Ortalama hesaplama gün aralığı",
            "acceptance record id" => "Mal kabul kayıt kimliği",
            "announcement id" => "Duyuru kimliği",
            _ => "İlgili alan"
        };
    }

    private static string BuildRequiredMessage(string label) =>
        label.EndsWith(" alan", StringComparison.OrdinalIgnoreCase)
            ? $"{label} zorunludur."
            : $"{label} alanı zorunludur.";

    private static string EnsureFieldPrefixIfMissing(string fieldLabel, string message)
    {
        if (string.IsNullOrWhiteSpace(fieldLabel) ||
            string.Equals(fieldLabel, "İstek", StringComparison.OrdinalIgnoreCase) ||
            message.StartsWith(fieldLabel, StringComparison.OrdinalIgnoreCase))
        {
            return message;
        }

        return $"{fieldLabel}: {message}";
    }

    private static string StripParameterSuffix(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return string.Empty;
        }

        var trimmed = message.Trim();
        var paramIndex = trimmed.IndexOf(" (Parameter '", StringComparison.Ordinal);
        return paramIndex > 0 ? trimmed[..paramIndex].Trim() : trimmed;
    }

    [GeneratedRegex(@"^(?<name>[A-Za-z_][A-Za-z0-9_]*)\[(?<index>\d+)\]$", RegexOptions.CultureInvariant)]
    private static partial Regex IndexedSegmentRegex();

    [GeneratedRegex(@"must be between (?<min>-?\d+(?:[.,]\d+)?) and (?<max>-?\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RangeBetweenRegex();

    [GeneratedRegex(@"minimum length of '?(?<min>\d+)'? and a maximum length of '?(?<max>\d+)'?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MinMaxLengthRegex();

    [GeneratedRegex(@"maximum length of '?(?<max>\d+)'?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaxLengthRegex();

    [GeneratedRegex(@"minimum length of '?(?<min>\d+)'?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MinLengthRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+is required(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectRequiredRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+(?:can not be empty|cannot be empty)(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectEmptyRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+must be between\s+(?<min>-?\d+(?:[.,]\d+)?)\s+and\s+(?<max>-?\d+(?:[.,]\d+)?)(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectBetweenRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+must be greater than zero(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectGreaterThanZeroRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+(?:can not be negative|cannot be negative|must be a non-negative number.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectNonNegativeRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+(?:can not be longer than|cannot be longer than|can not exceed|cannot exceed)\s+(?<max>\d+)\s+characters(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectMaxCharsRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+must be at least\s+(?<min>\d+)\s+characters(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectMinCharsRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+must be\s+(?<count>\d+)\s+digits(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectExactDigitsRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+must be a valid integer(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectValidIntegerRegex();

    [GeneratedRegex(@"^(?<subject>.+?)\s+is invalid(?:\.|!)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectInvalidRegex();

    [GeneratedRegex(@"\\\\[A-Za-z0-9_.-]+\\[^\s]+", RegexOptions.CultureInvariant)]
    private static partial Regex UncPathRegex();

    [GeneratedRegex(@"\b[A-Za-z]:\\[^\s]+", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsDrivePathRegex();

    [GeneratedRegex(@"(?:^|\s)/(?:var|srv|etc|usr|opt|home|root|tmp)/[^\s]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnixSystemPathRegex();
}
