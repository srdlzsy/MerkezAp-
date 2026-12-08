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

    Task<DonemAnaliziDto> GetDonemAnaliziAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken);

    Task<TahsilatBankaMutabakatDto> GetTahsilatBankaMutabakatAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken);

    Task<KdvMatrahMutabakatDto> GetKdvMatrahMutabakatAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken);

    Task<EBelgeButunlukDto> GetEBelgeButunlukAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken);

    Task<YevmiyeSaglikDto> GetYevmiyeSaglikAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken);

    Task<YevmiyeFisDetayDto> GetYevmiyeDetayAsync(
        YevmiyeDetayRequest request,
        CancellationToken cancellationToken);

    Task<StokLojistikEtkisiDto> GetStokLojistikEtkisiAsync(
        MuhasebeIzlemeAralikRequest request,
        CancellationToken cancellationToken);
}
