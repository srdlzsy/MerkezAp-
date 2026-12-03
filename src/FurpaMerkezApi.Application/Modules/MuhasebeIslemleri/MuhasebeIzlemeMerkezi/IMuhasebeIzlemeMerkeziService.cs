namespace FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;

public interface IMuhasebeIzlemeMerkeziService
{
    Task<MuhasebeGunlukKokpitDto> GetGunlukKokpitAsync(
        MuhasebeIzlemeRequest request,
        CancellationToken cancellationToken);

    Task<PosMikroMutabakatDto> GetPosMikroMutabakatAsync(
        PosMikroMutabakatRequest request,
        CancellationToken cancellationToken);

    Task<ZRaporYevmiyeMutabakatDto> GetZRaporYevmiyeMutabakatAsync(
        MuhasebeIzlemeRequest request,
        CancellationToken cancellationToken);
}
