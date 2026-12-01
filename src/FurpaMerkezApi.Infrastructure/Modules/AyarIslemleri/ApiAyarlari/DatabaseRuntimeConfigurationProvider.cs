using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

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

    public DateTime? LastSuccessfulRefreshUtc { get; private set; }
    public string? LastRefreshError { get; private set; }

    public override void Load()
    {
        try
        {
            RefreshCoreAsync(notify: false, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            LastRefreshError = exception.Message;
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

    private async Task<bool> RefreshCoreAsync(bool notify, CancellationToken cancellationToken)
    {
        var next = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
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
            using var document = JsonDocument.Parse(normalizedJson);
            Flatten(next, sectionName, document.RootElement);
        }

        var changed = Data.Count != next.Count || Data.Any(item =>
            !next.TryGetValue(item.Key, out var value) || !string.Equals(item.Value, value, StringComparison.Ordinal));

        LastSuccessfulRefreshUtc = DateTime.UtcNow;
        LastRefreshError = null;
        if (!changed) return false;

        Data = next;
        if (notify) OnReload();
        return true;
    }

    private static void Flatten(IDictionary<string, string?> target, string path, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Flatten(target, $"{path}:{property.Name}", property.Value);
                }
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Flatten(target, $"{path}:{index++}", item);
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
