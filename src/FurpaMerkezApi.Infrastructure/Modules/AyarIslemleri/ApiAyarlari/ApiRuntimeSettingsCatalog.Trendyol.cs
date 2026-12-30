using System.Globalization;
using System.Text.Json;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using Microsoft.Extensions.Configuration;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;

public sealed partial class ApiRuntimeSettingsCatalog
{
    private static ApiRuntimeSettingDefinition BuildTrendyolDefinition(IConfiguration baseline)
    {
        var definition = Define<TrendyolGoOperationalOptions>(TrendyolGoOptions.SectionName,
            "Trendyol Go Calisma Ayarlari",
            "API, onizleme, takip kuyrugu ve sube PostgreSQL baglantisini yonetir. " +
            "Fiyat listesi, stok esigi, kasa aktarimi ac/kapat ve magaza eslestirmeleri Trendyol Go Yonetim ekranindadir. " +
            "Parola, API anahtarlari ve servis kimligi sunucu ayarlarinda kalir. Trendyol yazim paketleri 1000 urundur.",
            "Entegrasyon", "Kritik", true, baseline, ValidateTrendyol,
            [
                Bool("enabled", "Trendyol Go API erisimi etkin", true),
                Select("executionMode", "Aktarım modu", [
                    Option(TrendyolGoOptions.DurableQueue, "Kalıcı kuyruk"),
                    Option(TrendyolGoOptions.Direct, "Doğrudan aktarım")
                ], true, "Önce bekleyen işleri tamamlayın. Değişiklik API yeniden başlatılınca uygulanır. Doğrudan modda mağazalar ve kasa aktarım izni dosyadan okunur. Otomatik tekrar ve kalıcı takip yoktur."),
                Bool("managementStorageEnabled", "Kalıcı modda yönetim ayarlarını DB'den kullan", true, "Doğrudan modda bu ayar dikkate alınmaz. Mevcut kayıtlar silinmez."),
                Bool("queueMaintenance.enabled", "Kuyruk geçmişini otomatik temizle", true, "Bekleyen işler ve teslim edilemeyen kasa görevleri korunur."),
                Number("queueMaintenance.historyRetentionDays", "Başarılı aktarım geçmişi (gün)", 1, 365, "Varsayılan 7 gün."),
                Number("queueMaintenance.failureRetentionDays", "Sonuçlanan Trendyol hataları (gün)", 1, 365, "Varsayılan 7 gün."),
                Number("queueMaintenance.failureDetailHours", "Hatalı ürün ayrıntıları (saat)", 1, 8760),
                Number("queueMaintenance.timeBudgetSeconds", "Bakım süresi (saniye)", 5, 120),
                Number("queueMaintenance.batchSize", "Bakim turunde tablo basina kayit siniri", 10, 500, "Kucuk paketlerle arka planda temizlenir; aktarim kuyrugunu bekletmez."),
                Number("queueMaintenance.intervalMinutes", "Kuyruk bakim araligi (dakika)", 1, 1440),
                Number("timeoutSeconds", "Trendyol istek zaman asimi (sn)", 1, 300),
                Number("previewRefreshIntervalSeconds", "Onizleme yenileme araligi (sn)", 60, 86400),
                NumberList("previewWarmupStoreIds", "Baslangicta hazirlanacak magaza numaralari", "Yalniz gerekli Trendyol magaza numaralarini girin; bos liste gereksiz baslangic sorgularini onler."),
                Number("previewPageParallelism", "Onizleme paralel okuma sayisi", 1, 5),
                Number("previewFetchPageSize", "Onizleme okuma sayfa boyutu", 1, 100, "Trendyol yazim paketini degistirmez; yazimlar 1000'lik devam eder."),
                Number("batchFollowUpParallelism", "Batch sonuc takibi paralellik", 1, 16),
                Number("batchFollowUpCycleSize", "Tur basina batch takip sayisi", 1, 1000),
                Number("batchFollowUpWorkerIntervalSeconds", "Batch takip araligi (sn)", 1, 300),
                Bool("bulkDispatchOnlineBranchesOnly", "Toplu gonderimde yalniz online subeler", true, "Sube_Kasa_Tanimlari.online_satis_yapabilir=1 ve aktif Trendyol eslestirmesi birlikte aranir. Siparis listesini veya tekil manuel gonderimi degistirmez."),
                NumberList("bulkDispatchExcludedWarehouseNos", "Toplu gonderim disindaki depolar", "Varsayilan 50 test deposudur. Listeden cikarmak yalniz toplu gonderim hedefini degistirir."),
                Number("branchPosPriceSync.parallelism", "Ayni anda farkli subeye aktarim", 1, 4, "Varsayilan 2; 1 yapilarak seri aktarima donulur. Ayni subede tek islem kilidi korunur."),
                Number("branchPosPriceSync.writeBatchSize", "Kasa yazım paketi (ürün)", 1, 250, "Varsayılan 100. Yalnız şube PostgreSQL aktarımını etkiler. 1 ile her seferinde tek ürün işlenir."),
                Bool("branchPosPriceSync.branchFailureCooldownEnabled", "Baglanti hatasinda subeyi ortak beklet", description: "Ayni subenin diger gorevlerinde tekrar tekrar baglanti denenmesini azaltir; gorev silmez."),
                Number("branchPosPriceSync.branchFailureCooldownSeconds", "Sube ortak bekleme suresi (sn)", 30, 3600, "Gorevin kendi yeniden deneme suresi daha uzunsa o sure korunur."),
                Text("branchPosPriceSync.host", "Ortak PostgreSQL sunucusu", "Bos birakilmasi onerilir. Depo IP eslestirmesi yoksa bu adres, o da bossa BranchDetails.BranchIpAddress kullanilir."),
                new ApiRuntimeSettingFieldDto("branchPosPriceSync.warehouseHosts", "Depoya ozel PostgreSQL adresleri", "string-map", "Her satira depo numarasi ve sunucu adresini girin. Port ayri alandadir; kullanici veya parola girmeyin."),
                Number("branchPosPriceSync.port", "PostgreSQL portu", 1, 65535),
                Text("branchPosPriceSync.database", "PostgreSQL veritabani"),
                Text("branchPosPriceSync.username", "PostgreSQL kullanici adi", "Parola guvenlik nedeniyle sunucu yapilandirmasinda kalir."),
                Number("branchPosPriceSync.connectionTimeoutSeconds", "Sube baglanti zaman asimi (sn)", 1, 60),
                Number("branchPosPriceSync.commandTimeoutSeconds", "Sube komut zaman asimi (sn)", 1, 120),
                Number("branchPosPriceSync.workerIntervalSeconds", "Kasa kuyruk kontrol araligi (sn)", 10, 3600),
                Number("branchPosPriceSync.retryDelaySeconds", "Gorev yeniden deneme suresi (sn)", 30, 3600),
                Number("branchPosPriceSync.maxAttempts", "Otomatik deneme siniri", 1, 100),
                Number("catalog.defaultBrandId", "Varsayilan Trendyol marka numarasi", 0, 9007199254740991),
                Number("catalog.defaultCategoryId", "Varsayilan Trendyol kategori numarasi", 0, 9007199254740991)
            ]);
        return definition with
        {
            DefaultJson = JsonSerializer.Serialize(TrendyolGoOperationalOptions.Read(baseline), JsonOptions),
            ReadEffectiveValue = configuration => TrendyolGoOperationalOptions.Read(configuration)
        };
    }

    private static void ValidateTrendyol(TrendyolGoOperationalOptions value)
    {
        Require(value.ExecutionMode is TrendyolGoOptions.DurableQueue or TrendyolGoOptions.Direct, "Geçersiz Trendyol aktarım modu.");
        static void Between(long number, long min, long max, string label) =>
            Require(number >= min && number <= max, $"{label} {min}-{max} arasinda olmalidir.");
        Between(value.TimeoutSeconds, 1, 300, "Trendyol zaman asimi");
        Require(value.QueueMaintenance is not null, "Kuyruk bakim ayarlari bos olamaz.");
        Between(value.QueueMaintenance!.HistoryRetentionDays, 1, 365, "Basarili gecmis saklama suresi");
        Between(value.QueueMaintenance.FailureRetentionDays, 1, 365, "Trendyol hata gecmisi saklama suresi");
        Between(value.QueueMaintenance.FailureDetailHours, 1, 24 * value.QueueMaintenance.FailureRetentionDays, "Trendyol hata ayrintisi saklama saati");
        Between(value.QueueMaintenance.TimeBudgetSeconds, 5, 120, "Kuyruk bakim suresi (saniye)");
        Between(value.QueueMaintenance.BatchSize, 10, 500, "Kuyruk bakim paket boyutu");
        Between(value.QueueMaintenance.IntervalMinutes, 1, 1440, "Kuyruk bakim araligi");
        Between(value.PreviewRefreshIntervalSeconds, 60, 86400, "Onizleme yenileme araligi");
        Between(value.PreviewPageParallelism, 1, 5, "Onizleme paralellik");
        Between(value.PreviewFetchPageSize, 1, 100, "Onizleme okuma sayfa boyutu");
        Between(value.BatchFollowUpParallelism, 1, 16, "Batch takip paralellik");
        Between(value.BatchFollowUpCycleSize, value.BatchFollowUpParallelism, 1000, "Batch takip tur boyutu");
        Between(value.BatchFollowUpWorkerIntervalSeconds, 1, 300, "Batch takip araligi");
        Require(value.PreviewWarmupStoreIds is not null && value.PreviewWarmupStoreIds.Length <= 500 &&
            value.PreviewWarmupStoreIds.All(id => id is > 0 and <= 9007199254740991), "Magaza numaralari pozitif ve gecerli olmalidir.");
        Require(value.BulkDispatchExcludedWarehouseNos is not null && value.BulkDispatchExcludedWarehouseNos.Length <= 500 &&
            value.BulkDispatchExcludedWarehouseNos.All(id => id is > 0 and <= 9999), "Depo numaralari 1-9999 arasinda olmalidir.");
        Require(value.BranchPosPriceSync is not null && value.Catalog is not null, "Kasa ve katalog ayarlari bos olamaz.");
        var pos = value.BranchPosPriceSync!;
        Between(pos.Parallelism, 1, 4, "Kasa aktarim paralellik");
        Between(pos.WriteBatchSize, 1, 250, "Kasa yazım paketi");
        Between(pos.BranchFailureCooldownSeconds, 30, 3600, "Sube bekleme suresi");
        Between(pos.Port, 1, 65535, "PostgreSQL portu");
        Between(pos.ConnectionTimeoutSeconds, 1, 60, "Baglanti zaman asimi");
        Between(pos.CommandTimeoutSeconds, 1, 120, "Komut zaman asimi");
        Between(pos.WorkerIntervalSeconds, 10, 3600, "Kasa kuyruk araligi");
        Between(pos.RetryDelaySeconds, 30, 3600, "Yeniden deneme suresi");
        Between(pos.MaxAttempts, 1, 100, "Deneme siniri");
        Require(pos.Host is not null && (pos.Host.Length == 0 || IsTrendyolPosHost(pos.Host)), "Ortak PostgreSQL adresi gecersiz.");
        Require(!string.IsNullOrWhiteSpace(pos.Database) && pos.Database.Length <= 128 && !pos.Database.Any(char.IsControl), "PostgreSQL veritabani adi gecersiz.");
        Require(!string.IsNullOrWhiteSpace(pos.Username) && pos.Username.Length <= 128 && !pos.Username.Any(char.IsControl), "PostgreSQL kullanici adi gecersiz.");
        Require(pos.WarehouseHosts is not null && pos.WarehouseHosts.Count <= 500, "Depo IP listesi gecersiz.");
        foreach (var (key, host) in pos.WarehouseHosts!)
            Require(int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var warehouse) &&
                warehouse is > 0 and <= 9999 && key == warehouse.ToString(CultureInfo.InvariantCulture) && IsTrendyolPosHost(host),
                "Depo IP eslestirmesinde depo numarasi ve yalniz sunucu adresi kullanin; port veya parola yazmayin.");
        Between(value.Catalog!.DefaultBrandId, 0, 9007199254740991, "Marka numarasi");
        Between(value.Catalog.DefaultCategoryId, 0, 9007199254740991, "Kategori numarasi");
    }

    private static bool IsTrendyolPosHost(string? value) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 253 && value == value.Trim() && !value.Contains(';') &&
        Uri.CheckHostName(value) != UriHostNameType.Unknown;
}
