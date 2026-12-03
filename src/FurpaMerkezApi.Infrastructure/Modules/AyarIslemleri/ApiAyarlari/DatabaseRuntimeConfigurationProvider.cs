using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;

public interface IApiRuntimeConfigurationRefresher
{
    DateTime? LastSuccessfulRefreshUtc { get; }
    string? LastRefreshError { get; }
    Task<bool> RefreshAsync(CancellationToken cancellationToken = default);
}

public sealed class DatabaseRuntimeConfigurationSource(
    string connectionString,
    ApiRuntimeSettingsCatalog catalog) : IConfigurationSource
{
    private readonly string connectionString = BuildConnectionString(connectionString);

    public DatabaseRuntimeConfigurationProvider? Provider { get; private set; }

    public IConfigurationProvider Build(IConfigurationBuilder builder)
    {
        Provider = new DatabaseRuntimeConfigurationProvider(connectionString, catalog);
        return Provider;
    }

    private static string BuildConnectionString(string value)
    {
        var builder = new SqlConnectionStringBuilder(value);
        builder.ConnectTimeout = builder.ConnectTimeout <= 0 ? 3 : Math.Min(builder.ConnectTimeout, 3);
        builder.ApplicationName = "FurpaMerkezApi-RuntimeSettings";
        return builder.ConnectionString;
    }
}

public sealed class DatabaseRuntimeConfigurationProvider(
    string connectionString,
    ApiRuntimeSettingsCatalog catalog) : ConfigurationProvider, IApiRuntimeConfigurationRefresher
{
    private readonly SemaphoreSlim refreshLock = new(1, 1);
    private volatile IReadOnlyDictionary<string, string> activeSectionOverrides =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public DateTime? LastSuccessfulRefreshUtc { get; private set; }
    public string? LastRefreshError { get; private set; }

    public bool TryGetSectionOverrideJson(string sectionName, out string? normalizedJson)
    {
        if (activeSectionOverrides.TryGetValue(sectionName, out var value))
        {
            normalizedJson = value;
            return true;
        }

        normalizedJson = null;
        return false;
    }

    public override void Load()
    {
        try
        {
            RefreshCoreAsync(notify: false, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            LastRefreshError = exception.Message;
            activeSectionOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        await refreshLock.WaitAsync(cancellationToken);
        try
        {
            return await RefreshCoreAsync(notify: true, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LastRefreshError = exception.Message;
            return false;
        }
        finally
        {
            refreshLock.Release();
        }
    }

    internal bool ApplyOverridesForTesting(
        IReadOnlyDictionary<string, string> overrides,
        bool notify = true)
    {
        var next = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var nextOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (sectionName, rawJson) in overrides)
        {
            if (!catalog.Contains(sectionName)) continue;
            var normalizedJson = catalog.NormalizeAndValidate(sectionName, rawJson);
            nextOverrides[sectionName] = normalizedJson;
            using var document = JsonDocument.Parse(normalizedJson);
            FlattenJson(next, sectionName, document.RootElement);
        }

        return CommitState(next, nextOverrides, notify);
    }

    private async Task<bool> RefreshCoreAsync(bool notify, CancellationToken cancellationToken)
    {
        var next = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var nextOverrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandTimeout = 5;
        command.CommandText = """
            SELECT section_name, value_json
            FROM dbo.api_runtime_settings WITH (READCOMMITTEDLOCK)
            WHERE is_active = 1;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var sectionName = reader.GetString(0);
            if (!catalog.Contains(sectionName)) continue;
            var normalizedJson = catalog.NormalizeAndValidate(sectionName, reader.GetString(1));
            nextOverrides[sectionName] = normalizedJson;
            using var document = JsonDocument.Parse(normalizedJson);
            FlattenJson(next, sectionName, document.RootElement);
        }

        return CommitState(next, nextOverrides, notify);
    }

    private bool CommitState(
        Dictionary<string, string?> next,
        Dictionary<string, string> nextOverrides,
        bool notify)
    {
        var previousOverrides = activeSectionOverrides;
        var dataChanged = Data.Count != next.Count || Data.Any(item =>
            !next.TryGetValue(item.Key, out var value) || !string.Equals(item.Value, value, StringComparison.Ordinal));
        var overridesChanged = previousOverrides.Count != nextOverrides.Count || previousOverrides.Any(item =>
            !nextOverrides.TryGetValue(item.Key, out var value) || !string.Equals(item.Value, value, StringComparison.Ordinal));

        LastSuccessfulRefreshUtc = DateTime.UtcNow;
        LastRefreshError = null;
        if (!dataChanged && !overridesChanged) return false;

        activeSectionOverrides = nextOverrides;
        Data = next;
        if (notify) OnReload();
        return true;
    }

    internal static void FlattenJson(IDictionary<string, string?> target, string path, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    FlattenJson(target, $"{path}:{property.Name}", property.Value);
                }
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    FlattenJson(target, $"{path}:{index++}", item);
                }
                break;
            case JsonValueKind.String:
                target[path] = element.GetString();
                break;
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
                target[path] = element.GetRawText();
                break;
            case JsonValueKind.Null:
                target[path] = null;
                break;
        }
    }
}

internal static class ApiRuntimeConfigurationBinder
{
    public static T Read<T>(IConfiguration configuration, string sectionName)
        where T : class, new()
    {
        if (TryGetDatabaseOverrideJson(configuration, sectionName, out var normalizedJson))
        {
            return JsonSerializer.Deserialize<T>(normalizedJson!, ApiRuntimeSettingsCatalog.JsonOptions) ?? new T();
        }

        return configuration.GetSection(sectionName).Get<T>() ?? new T();
    }

    public static void Bind<T>(IConfiguration configuration, string sectionName, T target)
        where T : class
    {
        if (TryGetDatabaseOverrideJson(configuration, sectionName, out var normalizedJson))
        {
            var overrideValues = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            using var document = JsonDocument.Parse(normalizedJson!);
            DatabaseRuntimeConfigurationProvider.FlattenJson(overrideValues, sectionName, document.RootElement);
            var isolatedConfiguration = new ConfigurationBuilder()
                .AddInMemoryCollection(overrideValues)
                .Build();
            isolatedConfiguration.GetSection(sectionName).Bind(target);
            return;
        }

        configuration.GetSection(sectionName).Bind(target);
    }

    private static bool TryGetDatabaseOverrideJson(
        IConfiguration configuration,
        string sectionName,
        out string? normalizedJson)
    {
        if (configuration is IConfigurationRoot root)
        {
            foreach (var provider in root.Providers.Reverse())
            {
                if (provider is DatabaseRuntimeConfigurationProvider dbProvider &&
                    dbProvider.TryGetSectionOverrideJson(sectionName, out normalizedJson))
                {
                    return true;
                }
            }
        }

        normalizedJson = null;
        return false;
    }
}

internal sealed class ApiRuntimeSectionConfigureOptions<TOptions>(
    IConfiguration configuration,
    string sectionName) : IConfigureOptions<TOptions>
    where TOptions : class
{
    public void Configure(TOptions options) =>
        ApiRuntimeConfigurationBinder.Bind(configuration, sectionName, options);
}
