using System.Data.Common;
using System.Net;
using System.Security.Claims;
using System.Text;
using FurpaMerkezApi.WebApi.Configuration;
using FurpaMerkezApi.WebApi.Filters;
using FurpaMerkezApi.WebApi.HealthChecks;
using FurpaMerkezApi.WebApi.Logging;
using FurpaMerkezApi.WebApi.Middleware;
using FurpaMerkezApi.WebApi.Security;
using FurpaMerkezApi.WebApi.Services;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using ApiDataProtectionOptions = FurpaMerkezApi.WebApi.Configuration.DataProtectionOptions;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
PdfSharpConfiguration.EnsureInitialized();

var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsDevelopment())
{
    builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
}

var apiRuntimeSettingsCatalog = ApiRuntimeSettingsCatalog.Create(builder.Configuration);
DatabaseRuntimeConfigurationSource? apiRuntimeConfigurationSource = null;
var authConnectionForRuntimeSettings = builder.Configuration.GetConnectionString("AuthConnection");
if (!string.IsNullOrWhiteSpace(authConnectionForRuntimeSettings))
{
    apiRuntimeConfigurationSource = new DatabaseRuntimeConfigurationSource(
        authConnectionForRuntimeSettings,
        apiRuntimeSettingsCatalog);
    ((IConfigurationBuilder)builder.Configuration).Add(apiRuntimeConfigurationSource);
}

var hostingOptions = builder.Configuration.GetSection("Hosting").Get<ApiHostingOptions>() ?? new ApiHostingOptions();
var reverseProxyOptions = builder.Configuration.GetSection("ReverseProxy").Get<ReverseProxyOptions>() ?? new ReverseProxyOptions();
var corsOptions = builder.Configuration.GetSection("Cors").Get<ApiCorsOptions>() ?? new ApiCorsOptions();
var dataProtectionOptions = builder.Configuration.GetSection("DataProtection").Get<ApiDataProtectionOptions>() ?? new ApiDataProtectionOptions();
var mainMikroDatabaseName = ResolveDatabaseName(
    builder.Configuration.GetConnectionString("MikroConnection"));

ValidateProductionConfiguration(builder.Configuration, builder.Environment, hostingOptions, reverseProxyOptions);

builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Services.Configure<FileLoggingOptions>(builder.Configuration.GetSection("Logging:File"));
builder.Logging.Services.AddSingleton<ILoggerProvider, DailyFileLoggerProvider>();

if (builder.Environment.IsDevelopment())
{
    builder.Logging.AddDebug();
}

// -------------------- SERVICES --------------------

builder.Services.Configure<ApiAuthOptions>(builder.Configuration.GetSection("Auth"));
builder.Services.Configure<LegacyEDespatchBridgeOptions>(
    builder.Configuration.GetSection(LegacyEDespatchBridgeOptions.SectionName));
builder.Services.AddControllers(options =>
{
    options.Filters.Add<WarehouseAccessFilter>();
    options.Filters.Add<DocumentDateToleranceFilter>();
});
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    var defaultFactory = options.InvalidModelStateResponseFactory;

    options.InvalidModelStateResponseFactory = context =>
    {
        if (IsCompanyReceivingCreateRequest(context.HttpContext.Request))
        {
            var logger = context.HttpContext.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("FurpaMerkezApi.WebApi.Validation.CompanyReceiving");

            logger.LogWarning(
                "Company receiving request model validation failed. Method={Method}; Path={Path}; QueryString={QueryString}; UserId={UserId}; ValidationErrors={ValidationErrors}",
                context.HttpContext.Request.Method,
                context.HttpContext.Request.Path,
                context.HttpContext.Request.QueryString.Value,
                context.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier),
                FormatModelStateErrors(context.ModelState));
        }

        var result = defaultFactory(context);
        if (result is ObjectResult { Value: ValidationProblemDetails problemDetails })
        {
            problemDetails.Title = "Gecersiz istek";
            problemDetails.Detail = "Eksik veya hatali alanlari kontrol edip yeniden deneyin.";
            problemDetails.Instance = context.HttpContext.Request.Path;

            foreach (var field in problemDetails.Errors.Keys.ToArray())
            {
                problemDetails.Errors[field] = problemDetails.Errors[field]
                    .Select(message => LocalizeModelValidationMessage(field, message))
                    .ToArray();
            }

            var correlationId = RequestCorrelation.GetCurrent(context.HttpContext);
            if (!string.IsNullOrWhiteSpace(correlationId))
            {
                problemDetails.Extensions["correlationId"] = correlationId;
            }
        }

        return result;
    };
});
builder.Services.AddHealthChecks()
    .AddCheck<CoreDependenciesHealthCheck>(
        "core_dependencies",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["ready"])
    .AddCheck<OperationsExportWritableHealthCheck>(
        "operations_export_path",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["ready"])
    .AddCheck<BackgroundWorkersHealthCheck>(
        "background_workers",
        failureStatus: HealthStatus.Unhealthy,
        tags: ["ready"]);

builder.Services.AddRouting(options =>
{
    options.LowercaseUrls = true;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IInvoicePdfPrintOptimizer, InvoicePdfPrintOptimizer>();
builder.Services.AddSingleton<IReceivedWarehouseOrderPdfRenderer, ReceivedWarehouseOrderPdfRenderer>();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto |
        ForwardedHeaders.XForwardedHost;
    options.RequireHeaderSymmetry = false;
    options.ForwardLimit = null;

    if (reverseProxyOptions.TrustAllNetworks)
    {
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
        return;
    }

    foreach (var proxyAddress in reverseProxyOptions.KnownProxies
                 .Where(value => !string.IsNullOrWhiteSpace(value))
                 .Select(value => value.Trim())
                 .Distinct(StringComparer.OrdinalIgnoreCase))
    {
        if (IPAddress.TryParse(proxyAddress, out var parsedAddress))
        {
            options.KnownProxies.Add(parsedAddress);
        }
    }
});

const string CorsPolicyName = "ConfiguredOrigins";

builder.Services.AddCors(options =>
{
    options.AddPolicy(CorsPolicyName, policy =>
    {
        var allowedOrigins = corsOptions.AllowedOrigins
            .Where(origin => !string.IsNullOrWhiteSpace(origin))
            .Select(origin => origin.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (allowedOrigins.Length == 0)
        {
            return;
        }

        policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod();

        if (corsOptions.AllowCredentials)
        {
            policy.AllowCredentials();
        }
    });
});

// DataProtection
var dataProtectionKeysPath = string.IsNullOrWhiteSpace(dataProtectionOptions.KeysPath)
    ? Path.Combine(builder.Environment.ContentRootPath, "AppDataKeys")
    : Path.IsPathRooted(dataProtectionOptions.KeysPath)
        ? dataProtectionOptions.KeysPath
        : Path.Combine(builder.Environment.ContentRootPath, dataProtectionOptions.KeysPath);

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(
        new DirectoryInfo(dataProtectionKeysPath))
    .SetApplicationName(dataProtectionOptions.ApplicationName);

// Clean Architecture DI
builder.Services.AddCleanArchitecture(builder.Configuration);
builder.Services.AddSingleton(apiRuntimeSettingsCatalog);
if (apiRuntimeConfigurationSource?.Provider is not null)
{
    builder.Services.AddSingleton<IApiRuntimeConfigurationRefresher>(apiRuntimeConfigurationSource.Provider);
    builder.Services.AddScoped<IApiRuntimeSettingsService, ApiRuntimeSettingsService>();
    builder.Services.AddHostedService<ApiRuntimeSettingsRefreshWorker>();
}

var app = builder.Build();

// -------------------- PIPELINE --------------------

// DB init
await app.InitializeDatabaseAsync();

if (reverseProxyOptions.Enabled)
{
    app.UseForwardedHeaders();
}

if (!app.Environment.IsDevelopment() && hostingOptions.UseHsts)
{
    app.UseHsts();
}

if (hostingOptions.EnforceHttps)
{
    app.UseHttpsRedirection();
}

// Swagger
if (hostingOptions.EnableSwagger)
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "FurpaMerkezApi v1");
        options.RoutePrefix = "swagger";
    });
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();

// CORS (BURASI KRITIK - HER SEYDEN ONCE OLMALI)
app.UseCors(CorsPolicyName);

// Exception middleware (CORS'TAN SONRA OLMASI DAHA GUVENLI)
app.UseMiddleware<ExceptionHandlingMiddleware>();

// Auth
app.UseAuthentication();
app.UseAuthorization();

// Default endpoint
app.MapGet("/", () =>
{
    if (!hostingOptions.ExposeDiagnosticsOnRoot)
    {
        return Results.Ok(new
        {
            service = "FurpaMerkezApi",
            status = "Running"
        });
    }

    return Results.Ok(new
    {
        service = "FurpaMerkezApi",
        architecture = "Clean Architecture",
        authDatabase = "FurpaMerkezDb",
        businessDatabase = mainMikroDatabaseName,
        swagger = hostingOptions.EnableSwagger ? "/swagger" : string.Empty,
        status = "Running"
    });
})
.AllowAnonymous();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = WriteHealthCheckResponseAsync
})
.AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = registration => registration.Tags.Contains("ready"),
    ResponseWriter = WriteHealthCheckResponseAsync
})
.AllowAnonymous();

// Controllers
app.MapControllers();

app.Run();

static bool IsCompanyReceivingCreateRequest(HttpRequest request) =>
    HttpMethods.IsPost(request.Method) &&
    (request.Path.StartsWithSegments("/api/mal-kabul-islemleri/firma-mal-kabulleri") ||
     request.Path.StartsWithSegments("/api/mal-kabul-islemleri/mal-kabuller/firma"));

static string FormatModelStateErrors(ModelStateDictionary modelState)
{
    const int maxErrors = 20;

    var errors = modelState
        .Where(item => item.Value?.Errors.Count > 0)
        .SelectMany(item => item.Value!.Errors.Select(error =>
            $"{item.Key}: {ResolveModelStateErrorMessage(error)}"))
        .Take(maxErrors + 1)
        .ToArray();

    if (errors.Length <= maxErrors)
    {
        return string.Join(" | ", errors);
    }

    return string.Join(" | ", errors.Take(maxErrors)) + " | ...";
}

static string ResolveModelStateErrorMessage(ModelError error) =>
    !string.IsNullOrWhiteSpace(error.ErrorMessage)
        ? error.ErrorMessage
        : error.Exception?.Message ?? "Gecersiz deger.";

static string LocalizeModelValidationMessage(string field, string message)
{
    if (string.IsNullOrWhiteSpace(message))
    {
        return $"{field} alani gecersiz.";
    }

    var normalized = message.ToLowerInvariant();
    if (normalized.Contains(" is required") ||
        normalized.Contains("the value '' is invalid") ||
        normalized.Contains("a non-empty request body is required"))
    {
        return $"{field} alani zorunludur.";
    }

    if (normalized.Contains("could not be converted") ||
        normalized.Contains("is not valid for") ||
        normalized.Contains("invalid value"))
    {
        return $"{field} alani beklenen formatta degil.";
    }

    return message;
}

static string ResolveDatabaseName(string? connectionString)
{
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        return "NotConfigured";
    }

    try
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        foreach (var key in new[] { "Database", "Initial Catalog" })
        {
            if (builder.TryGetValue(key, out var value) &&
                !string.IsNullOrWhiteSpace(Convert.ToString(value)))
            {
                return Convert.ToString(value)!;
            }
        }
    }
    catch (ArgumentException)
    {
        // Production validation reports malformed or missing connection settings.
    }

    return "Unknown";
}

static void ValidateProductionConfiguration(
    IConfiguration configuration,
    IWebHostEnvironment environment,
    ApiHostingOptions hostingOptions,
    ReverseProxyOptions reverseProxyOptions)
{
    if (!environment.IsProduction())
    {
        return;
    }

    ValidateRequiredSetting(configuration, "ConnectionStrings:AuthConnection");
    ValidateRequiredSetting(configuration, "ConnectionStrings:FurpaConnection");

    var (mikroReadConnectionKey, mikroWriteConnectionKey) = ResolveMikroConnectionSettingKeys(configuration);
    ValidateRequiredSetting(configuration, $"ConnectionStrings:{mikroReadConnectionKey}");
    ValidateRequiredSetting(configuration, $"ConnectionStrings:{mikroWriteConnectionKey}");
    ValidateExpectedMikroDatabase(
        configuration,
        mikroReadConnectionKey,
        mikroWriteConnectionKey);

    if (configuration.GetValue("AxataSynchronization:Enabled", false))
    {
        ValidateRequiredSetting(configuration, "ConnectionStrings:AxataConnection");
    }

    var jwtSecret = configuration["Jwt:SecretKey"];

    if (string.IsNullOrWhiteSpace(jwtSecret) ||
        jwtSecret.Contains("Replace-Me", StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException(
            "Production JWT secret is missing or still using the placeholder value. Override Jwt__SecretKey before deployment.");
    }

}

static void ValidateExpectedMikroDatabase(
    IConfiguration configuration,
    string readConnectionKey,
    string writeConnectionKey)
{
    var expectedDatabase = configuration["MikroDatabase:ExpectedDatabase"]?.Trim();
    if (string.IsNullOrWhiteSpace(expectedDatabase))
    {
        return;
    }

    foreach (var connectionKey in new[] { readConnectionKey, writeConnectionKey }.Distinct(StringComparer.Ordinal))
    {
        var actualDatabase = ResolveDatabaseName(configuration.GetConnectionString(connectionKey));
        if (!actualDatabase.Equals(expectedDatabase, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Production Mikro connection '{connectionKey}' targets database '{actualDatabase}', " +
                $"but MikroDatabase:ExpectedDatabase requires '{expectedDatabase}'.");
        }
    }
}

static void ValidateRequiredSetting(IConfiguration configuration, string key)
{
    if (!string.IsNullOrWhiteSpace(configuration[key]))
    {
        return;
    }

    throw new InvalidOperationException($"Required production setting '{key}' is missing.");
}

static (string ReadConnectionKey, string WriteConnectionKey) ResolveMikroConnectionSettingKeys(IConfiguration configuration)
{
    var profile = configuration["MikroDatabase:Profile"];

    if (string.IsNullOrWhiteSpace(profile) || profile.Equals("Split", StringComparison.OrdinalIgnoreCase))
    {
        var writeConnectionKey = string.IsNullOrWhiteSpace(configuration["ConnectionStrings:MikroWriteConnection"])
            ? "testMikroConnection"
            : "MikroWriteConnection";

        return ("MikroConnection", writeConnectionKey);
    }

    if (profile.Equals("Test", StringComparison.OrdinalIgnoreCase))
    {
        return ("testMikroConnection", "testMikroConnection");
    }

    if (profile.Equals("Live", StringComparison.OrdinalIgnoreCase))
    {
        return ("MikroConnection", "MikroConnection");
    }

    throw new InvalidOperationException(
        "Configuration value 'MikroDatabase:Profile' must be one of: Split, Test, Live.");
}

static Task WriteHealthCheckResponseAsync(HttpContext httpContext, HealthReport report)
{
    httpContext.Response.ContentType = "application/json";

    var response = new
    {
        status = report.Status.ToString(),
        durationMilliseconds = Math.Round(report.TotalDuration.TotalMilliseconds, 2),
        checks = report.Entries.ToDictionary(
            entry => entry.Key,
            entry => new
            {
                status = entry.Value.Status.ToString(),
                durationMilliseconds = Math.Round(entry.Value.Duration.TotalMilliseconds, 2),
                description = entry.Value.Description,
                data = entry.Value.Data
            })
    };

    return httpContext.Response.WriteAsJsonAsync(response);
}

public partial class Program;
