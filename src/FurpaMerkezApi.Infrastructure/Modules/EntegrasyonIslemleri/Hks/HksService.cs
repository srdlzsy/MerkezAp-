using System.Reflection;
using System.Runtime.Serialization;
using System.ServiceModel;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.Hks;
using Microsoft.Extensions.Configuration;
using HksGenel = FurpaMerkezApi.Infrastructure.Services.ServiceReferences.Hks.Genel;
using HksUrun = FurpaMerkezApi.Infrastructure.Services.ServiceReferences.Hks.Urun;
using HksBildirim = FurpaMerkezApi.Infrastructure.Services.ServiceReferences.Hks.Bildirim;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.Hks;

public sealed class HksService(IConfiguration configuration) : IHksService
{
    private const string PermissionPrefix = "entegrasyon-islemleri.hks.";
    private const string SuccessCode = "GTBWSRV0000001";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        IncludeFields = true,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 24
    };

    private static readonly IReadOnlyDictionary<string, HksOperation> Operations = CreateOperations();

    public IReadOnlyCollection<HksOperationDto> GetOperations() => Operations.Values
        .Select(operation =>
        {
            var disabledReason = GetDisabledReason(operation);
            return new HksOperationDto(
                operation.Code,
                operation.Service,
                operation.Name,
                operation.PermissionCode,
                operation.IsWrite,
                disabledReason is null,
                JsonSerializer.SerializeToElement(CreateTemplate(operation.PayloadType), JsonOptions),
                disabledReason);
        })
        .ToArray();

    private string? GetDisabledReason(HksOperation operation)
    {
        if (!configuration.GetValue("Hks:Enabled", true)) return "HKS erisimi API ayarlarinda kapali.";
        var credentialError = GetCredentialError(
            configuration["Hks:UserName"], configuration["Hks:Password"], configuration["Hks:ServicePassword"]);
        if (credentialError is not null) return credentialError;
        return operation.IsWrite && !configuration.GetValue<bool>("Hks:EnableNotifications")
            ? "HKS bildirim kaydi API ayarlarinda kapali." : null;
    }

    public async Task<JsonElement> ExecuteAsync(
        string operationCode,
        JsonElement request,
        CancellationToken cancellationToken)
    {
        if (!Operations.TryGetValue(operationCode, out var operation))
        {
            throw new ArgumentException("Bilinmeyen HKS islemi.", nameof(operationCode));
        }

        if (!configuration.GetValue("Hks:Enabled", true))
        {
            throw new HksUnavailableException("HKS islemleri bu sunucuda kapali.");
        }

        if (operation.IsWrite && !configuration.GetValue<bool>("Hks:EnableNotifications"))
        {
            throw new HksUnavailableException("HKS bildirim kaydi bu sunucuda kapali.");
        }

        var userName = configuration["Hks:UserName"];
        var password = configuration["Hks:Password"];
        var servicePassword = configuration["Hks:ServicePassword"];
        var credentialError = GetCredentialError(userName, password, servicePassword);
        if (credentialError is not null)
        {
            throw new HksUnavailableException(credentialError);
        }

        if (request.ValueKind != (operation.PayloadType.IsArray ? JsonValueKind.Array : JsonValueKind.Object))
        {
            throw new ArgumentException("HKS istek yapisi gecersiz.", nameof(request));
        }

        object payload;
        try
        {
            payload = JsonSerializer.Deserialize(request, operation.PayloadType, JsonOptions)
                ?? throw new JsonException("Istek bos.");
        }
        catch (JsonException)
        {
            throw new ArgumentException("HKS istek alanlari gecersiz.", nameof(request));
        }

        if (operation.IsWrite)
        {
            var notifications = (HksBildirim.BildirimKayitIstek[])payload;
            if (notifications.Length is < 1 or > 100 ||
                notifications.Any(item => item is null || string.IsNullOrWhiteSpace(item.UniqueId)) ||
                notifications.Select(item => item.UniqueId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != notifications.Length)
            {
                throw new ArgumentException(
                    "HKS kaydi icin 1-100 bildirim ve her biri icin benzersiz UniqueId gereklidir.", nameof(request));
            }
        }

        var wrapper = Activator.CreateInstance(operation.RequestType)!;
        operation.RequestType.GetField("Istek")!.SetValue(wrapper, payload);
        operation.RequestType.GetField("UserName")!.SetValue(wrapper, userName);
        operation.RequestType.GetField("Password")!.SetValue(wrapper, password);
        operation.RequestType.GetField("ServicePassword")!.SetValue(wrapper, servicePassword);

        var client = CreateClient(operation.Service);
        try
        {
            var pending = (Task)operation.Method.Invoke(client, [wrapper])!;
            await pending.WaitAsync(cancellationToken);
            var result = pending.GetType().GetProperty("Result")!.GetValue(pending)!;
            var resultCode = (string?)result.GetType().GetField("IslemKodu")?.GetValue(result);

            // The HKS response code determines success, including when SOAP returned HTTP 200.
            var response = JsonSerializer.SerializeToElement(result, JsonOptions);
            if (operation.IsWrite && resultCode == SuccessCode &&
                response.TryGetProperty("Sonuc", out var outcome) && outcome.ValueKind == JsonValueKind.Null)
            {
                throw new HksUnavailableException("HKS kayit yaniti belirsiz; yeniden gondermeden once HKS'de kontrol edin.");
            }

            return response;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ((ICommunicationObject)client).Abort();
            throw new HksUnavailableException(
                operation.IsWrite
                    ? "HKS kayit sonucu belirsiz; yeniden gondermeden once HKS'de kontrol edin."
                    : "HKS sorgusu tamamlanamadi.", exception.InnerException);
        }
        catch (Exception exception) when (exception is TimeoutException or CommunicationException)
        {
            ((ICommunicationObject)client).Abort();
            throw new HksUnavailableException(
                operation.IsWrite
                    ? "HKS kayit sonucu belirsiz; yeniden gondermeden once HKS'de kontrol edin."
                    : "HKS sorgusu tamamlanamadi.", exception);
        }
        finally
        {
            var communication = (ICommunicationObject)client;
            if (communication.State != CommunicationState.Closed)
            {
                communication.Abort();
            }
        }
    }

    private static string? GetCredentialError(string? userName, string? password, string? servicePassword)
    {
        var missing = new List<string>(3);
        if (string.IsNullOrWhiteSpace(userName)) missing.Add("kullanici adi");
        if (string.IsNullOrWhiteSpace(password)) missing.Add("HKS parolasi");
        if (string.IsNullOrWhiteSpace(servicePassword)) missing.Add("web servis sifresi");
        return missing.Count == 0
            ? null
            : $"HKS sunucu ayarlarinda eksik: {string.Join(", ", missing)}. Sistem yoneticisine basvurun.";
    }

    private static object CreateClient(string service)
    {
        var binding = new BasicHttpBinding(BasicHttpSecurityMode.Transport)
        {
            OpenTimeout = TimeSpan.FromSeconds(10),
            SendTimeout = TimeSpan.FromSeconds(45),
            ReceiveTimeout = TimeSpan.FromSeconds(45),
            MaxBufferSize = 16 * 1024 * 1024,
            MaxReceivedMessageSize = 16 * 1024 * 1024
        };

        return service switch
        {
            "genel" => new HksGenel.GenelServiceClient(binding,
                new EndpointAddress("https://ws.gtb.gov.tr:8443/HKSGenelService")),
            "urun" => new HksUrun.UrunServiceClient(binding,
                new EndpointAddress("https://ws.gtb.gov.tr:8443/HKSUrunService")),
            "bildirim" => new HksBildirim.BildirimServiceClient(binding,
                new EndpointAddress("https://ws.gtb.gov.tr:8443/HKSBildirimService")),
            _ => throw new InvalidOperationException("Unknown HKS service.")
        };
    }

    private static IReadOnlyDictionary<string, HksOperation> CreateOperations()
    {
        var operations = new List<HksOperation>();
        Add("genel", typeof(HksGenel.GenelServiceClient), "references-view",
            "GenelServisIller", "GenelServisIlceler", "GenelServisBeldeler", "GenelServisUlkeler",
            "GenelServisHalIciIsyeri", "GenelServisIsletmeTurleri", "GenelServisDepolar", "GenelServisSubeler");
        Add("urun", typeof(HksUrun.UrunServiceClient), "references-view",
            "UrunServiceMalinNiteligi", "UrunServiceUretimSekilleri", "UrunServiceUrunBirimleri",
            "UrunServiceUrunCinsleri", "UrunServiceUrunMiktarBirimleri", "UrunServiceUrunler");
        Add("bildirim", typeof(HksBildirim.BildirimServiceClient), "notifications-view",
            "BildirimServisBelgeTipleriListesi", "BildirimServisBildirimEtiket", "BildirimServisBildirimTurleri",
            "BildirimServisBildirimcininYaptigiBildirimListesi", "BildirimServisBildirimciyeYapilanBildirimListesi",
            "BildirimServisKayitliKisiSorgu", "BildirimServisReferansKunyeler", "BildirimServisSifatListesi",
            "BildirimServisTopluKunye");
        Add("bildirim", typeof(HksBildirim.BildirimServiceClient), "notifications-create",
            "BildirimServisBildirimKaydet");
        return operations.ToDictionary(operation => operation.Code, StringComparer.OrdinalIgnoreCase);

        void Add(string service, Type clientType, string action, params string[] names)
        {
            foreach (var name in names)
            {
                var method = clientType.GetMethod(name + "Async")
                    ?? throw new InvalidOperationException($"HKS method {name} is missing from generated proxy.");
                var requestType = method.GetParameters().Single().ParameterType;
                var payloadType = requestType.GetField("Istek")?.FieldType
                    ?? throw new InvalidOperationException($"HKS method {name} has no request body.");
                operations.Add(new HksOperation(name, service, name,
                    PermissionPrefix + action, action == "notifications-create", payloadType, requestType, method));
            }
        }
    }

    private static object? CreateTemplate(Type type, int depth = 0)
    {
        if (depth > 6) return null;
        if (type == typeof(string)) return string.Empty;
        if (type == typeof(bool)) return false;
        if (type == typeof(DateTime)) return DateTime.Today;
        if (type.IsPrimitive || type == typeof(decimal)) return 0;
        if (type.IsArray) return new[] { CreateTemplate(type.GetElementType()!, depth + 1) };

        return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.CanWrite && property.GetCustomAttribute<DataMemberAttribute>() is not null)
            .ToDictionary(property => property.Name,
                property => CreateTemplate(property.PropertyType, depth + 1));
    }

    private sealed record HksOperation(
        string Code, string Service, string Name, string PermissionCode, bool IsWrite,
        Type PayloadType, Type RequestType, MethodInfo Method);
}

public sealed class HksUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);
