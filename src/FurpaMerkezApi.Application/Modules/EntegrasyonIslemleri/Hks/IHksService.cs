using System.Text.Json;

namespace FurpaMerkezApi.Application.Modules.EntegrasyonIslemleri.Hks;

public sealed record HksOperationDto(
    string Code,
    string Service,
    string Name,
    string PermissionCode,
    bool IsWrite,
    bool IsEnabled,
    JsonElement RequestTemplate,
    string? DisabledReason = null);

public interface IHksService
{
    IReadOnlyCollection<HksOperationDto> GetOperations();

    Task<JsonElement> ExecuteAsync(string operationCode, JsonElement request, CancellationToken cancellationToken);
}
