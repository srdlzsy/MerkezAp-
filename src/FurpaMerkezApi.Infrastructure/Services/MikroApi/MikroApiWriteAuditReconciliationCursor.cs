namespace FurpaMerkezApi.Infrastructure.Services.MikroApi;

internal sealed class MikroApiWriteAuditReconciliationCursor
{
    internal (DateTime CreatedAtUtc, Guid Id)? Last { get; set; }
}
