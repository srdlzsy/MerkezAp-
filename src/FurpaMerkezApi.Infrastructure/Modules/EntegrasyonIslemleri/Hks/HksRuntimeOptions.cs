namespace FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.Hks;

public sealed class HksRuntimeOptions
{
    public const string SectionName = "Hks";

    public bool Enabled { get; set; } = true;
    public bool EnableNotifications { get; set; }
}
