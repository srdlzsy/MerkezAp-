using Microsoft.Extensions.Options;

namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;

// Scoped: metadata mode stays stable during an operation; delivery queues are always durable.
internal sealed class TrendyolGoStorageMode(IOptionsMonitor<TrendyolGoOptions> options)
{
    public bool Enabled { get; } = options.CurrentValue.ManagementStorageEnabled;

    public const string DisabledMessage = "Veritabani yonetim ayarlari kapali; magaza ve eslestirmeler sunucu yapilandirmasindan alinir. Kalici aktarim takibi ve kasa kuyrugu calismaya devam eder.";
}
