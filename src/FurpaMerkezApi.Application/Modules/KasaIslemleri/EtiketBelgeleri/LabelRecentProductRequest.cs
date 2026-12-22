namespace FurpaMerkezApi.Application.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed record LabelRecentProductRequest(int WarehouseNo, int Take = 200)
{
    public const int MaximumTake = 1000;
}
