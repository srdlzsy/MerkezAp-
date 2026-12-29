using System.Text.Json;
using System.Text.Json.Serialization;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Application.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.Hks;
using FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenFirmaSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Services;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.Extensions.Configuration;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;

public sealed partial class ApiRuntimeSettingsCatalog
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IReadOnlyDictionary<string, ApiRuntimeSettingDefinition> definitions;

    private ApiRuntimeSettingsCatalog(IReadOnlyCollection<ApiRuntimeSettingDefinition> definitions)
    {
        this.definitions = definitions.ToDictionary(item => item.SectionName, StringComparer.OrdinalIgnoreCase);
    }

    internal IReadOnlyCollection<ApiRuntimeSettingDefinition> Definitions => definitions.Values.ToArray();
    public IReadOnlyCollection<string> SectionNames => definitions.Keys.ToArray();

    internal ApiRuntimeSettingDefinition Require(string sectionName) =>
        definitions.TryGetValue(sectionName, out var definition)
            ? definition
            : throw new KeyNotFoundException($"'{sectionName}' API tarafindan yonetilebilir bir ayar bolumu degildir.");

    public bool Contains(string sectionName) => definitions.ContainsKey(sectionName);

    internal string NormalizeAndValidate(string sectionName, string valueJson) =>
        Require(sectionName).NormalizeAndValidate(valueJson);

    public static ApiRuntimeSettingsCatalog Create(IConfiguration baselineConfiguration)
    {
        var definitions = new List<ApiRuntimeSettingDefinition>
        {
            BuildTrendyolDefinition(baselineConfiguration),
            Define<HksRuntimeOptions>(
                HksRuntimeOptions.SectionName,
                "Hal Kayit Sistemi",
                "HKS sorgulari ve bildirim kaydini yonetir. Kimlik bilgileri sunucu ortaminda kalir.",
                "Entegrasyon",
                "Kritik",
                true,
                baselineConfiguration,
                _ => { },
                [
                    Bool("enabled", "HKS sorgulari etkin", true, "Kapaliysa hicbir HKS sorgusu veya kaydi gonderilmez."),
                    Bool("enableNotifications", "HKS bildirim kaydi etkin", true,
                        "KUNYENET yazicisi durdurulup bekleyen kayitlar kontrol edilmeden acmayin. Acilsa bile ayri bildirim yetkisi gerekir.")
                ]),
            Define<GreenGrocerProductCaseOptions>(
                GreenGrocerProductCaseOptions.SectionName,
                "Manav Kasa Akisi",
                "Sube kasa talebi, sevk referansi ve ileri seviye miktar donusum davranisini yonetir.",
                "Manav ve Depo",
                "Yuksek",
                true,
                baselineConfiguration,
                ValidateGreenGrocer,
                [
                    Bool("enabled", "Manav kasa akisi etkin", description: "Manav kasa talebi ve sevk referansi ozelliklerinin ana salteridir."),
                    Select("workflowMode", "Calisma asamasi", [
                        Option(GreenGrocerWorkflowModes.Disabled, "Kapali"),
                        Option(GreenGrocerWorkflowModes.CaseRequestReference, "Kasa talebi referansi"),
                        Option(GreenGrocerWorkflowModes.CaseToEstimatedQuantity, "Kasa talebini tahmini miktara cevir"),
                        Option(GreenGrocerWorkflowModes.LinkedQuantity, "Mikro siparis baglantili miktar")
                    ], true, "Kasa talebinin yalniz referans olmasini veya tahmini/gercek miktara donusturulmesini belirler."),
                    Bool("orderLinkingEnabled", "Mikro siparis baglantisi", true, "Sevk satirini Mikro siparis satirina baglar. Yalniz LinkedQuantity asamasinda acilabilir."),
                    Bool("requireOrderUserManualApproval", "Sipariste manuel onay zorunlu", description: "Dusuk guvenli kasa katsayilarinda sube kullanicisinin elle onay vermesini zorunlu kilar."),
                    Bool("authDbProfileStorageEnabled", "Auth DB profil depolama", description: "Urun bazli kasa profillerini Auth DB uzerinden okumayi ve yonetmeyi acar."),
                    Bool("authDbTrackingEnabled", "Auth DB siparis ve sevk takibi", description: "Siparis ve sevk kasa snapshot kayitlarini Auth DB uzerinden takip eder."),
                    Number("sourceWarehouseNo", "Manav kaynak depo", 1, 9999, "Manav sevklerinin cikis yaptigi kaynak depo numarasidir."),
                    Number("defaultOverDeliveryTolerancePercent", "Fazla sevk toleransi (%)", 0, 500, "Takip acikken siparis miktarinin yuzde kac uzerine kadar normal kabul edilecegini belirler."),
                    Number("severeOverDeliveryMultiplier", "Kritik fazla sevk carpani", 1, 20, "Takip acikken sevk bu katsayiyi asarsa kritik fazla sevk kabul edilir.")
                ]),
            Define<MikroWriteBatchingOptions>(
                MikroWriteBatchingOptions.SectionName,
                "Mikro Yazim Paketleme",
                "Trigger yogunlugu olan Mikro hareketlerinin tekil guvenli writer ile yazilmasini yonetir.",
                "Mikro Yazim",
                "Yuksek",
                true,
                baselineConfiguration,
                ValidateBatching,
                [
                    Bool("interWarehouseShipmentEnabled", "Depolar arasi sevk", description: "Sevk satirlarini Mikro trigger yukunu azaltan guvenli writer ile yazar."),
                    Bool("warehouseReturnEnabled", "Depo iadesi", description: "Depo iadesi satirlarini guvenli writer ile yazar."),
                    Bool("movementExtraBulkEnabled", "Ek stok hareketlerini toplu yaz", true, "Depolar arası sevk ve depo iadesinde ilgili yazım seçeneği de açıksa STOK_HAREKETLERI_EK kayıtlarını 100 satırlık paketlerle yazar."),
                    Number("movementExtraBulkThreshold", "Toplu yazma için en az ek satır sayısı", 1, int.MaxValue, "Varsayılan 30 ek satırdır. Eşiğin altında mevcut yazma yöntemi kullanılır."),
                    Bool("companyReceivingEnabled", "Firma mal kabul", description: "Firma mal kabul satirlarini guvenli writer ile yazar."),
                    Bool("companyReturnEnabled", "Firma iadesi", description: "Firma iadesi satirlarini guvenli writer ile yazar."),
                    Bool("stockReceiptEnabled", "Stok giris ve zayiat", description: "Stok girisi ve zayiat satirlarini guvenli writer ile yazar."),
                    Bool("virmanEnabled", "Virman", description: "Virman satirlarini guvenli writer ile yazar."),
                    Bool("axataEnabled", "AXATA aktarimlari", description: "AXATA kaynakli Mikro hareketlerini guvenli writer ile yazar."),
                    Bool("greenGrocerReceivingEnabled", "Manav mal kabul", description: "Manav mal kabul satirlarini guvenli writer ile yazar."),
                    Bool("stockMovementWriteCoordinationEnabled", "Ortak hareket yazim kuyrugu", true, "Ayni Mikro veritabanina yazan tum API instance'larini SQL uzerinde tek guvenli kuyrukta koordine eder. Acil durumda kapatilarak eski davranisa donulebilir."),
                    Number("stockMovementWriteCoordinationTimeoutSeconds", "Ortak kuyruk bekleme siniri (sn)", 5, 300, "STOK_HAREKETLERI yazim sirasi icin beklenecek azami suredir."),
                    Number("bulkCopyTimeoutSeconds", "Yazim zaman asimi (sn)", 30, 1800, "Paketli Mikro yaziminin tamamlanmasi icin beklenecek azami suredir."),
                    Number("lockWaitTimeoutSeconds", "Kilit bekleme siniri (sn)", 5, 300, "Bir Mikro kilidinin serbest kalmasi icin beklenecek azami suredir. Asil yazim zaman asimindan bagimsizdir.")
                ]),
            Define<CompanyReceivingRulesOptions>(
                CompanyReceivingRulesOptions.SectionName,
                "Firma Mal Kabul Kurallari",
                "Urun modelinin Mikro kaynak depo haritasina gore hangi depoda firma mal kabul edilebilecegini yonetir.",
                "Mal Kabul",
                "Yuksek",
                true,
                baselineConfiguration,
                ValidateCompanyReceivingRules,
                [
                    Select("modelWarehouseValidationMode", "Model ve kaynak depo kontrolu", [
                        Option(CompanyReceivingModelWarehouseValidationModes.Disabled, "Kapali"),
                        Option(CompanyReceivingModelWarehouseValidationModes.Warn, "Yalniz uyar ve izin ver"),
                        Option(CompanyReceivingModelWarehouseValidationModes.Enforce, "Engelle")
                    ], true,
                    "Engelle modunda kaynak depoya atanmis model urunleri subede firma mal kabul edilemez. " +
                    "Urun kaynak depoya kabul edilip subeye depolar arasi sevk ile gonderilmelidir. " +
                    "Kaynak depo eslemesi olmayan modeller de subede yalniz izinli model listesindeyse kabul edilir."),
                    StringList("branchAllowedModelCodes", "Subede izinli modeller", "Subede dogrudan firma mal kabul edilebilecek model kodlari. Canli kural geregi yalniz 99 tanimlidir."),
                    Bool(
                        "allowRoutedProductsWithZeroAcceptance",
                        "Depo urununu sifir kabul ve otomatik iadeyle kaydet",
                        true,
                        "Depo urununu normal kabule acmaz. Irsaliye miktarini mal kabule, ayni miktari otomatik firma iadesine yazar; sube net stogu sifir kalir."),
                    Bool(
                        "legacyTerminalDecisionCompatibilityEnabled",
                        "Terminal 116 uyumlulugu",
                        true,
                        "Terminal 116 ve daha eski surumlerin API kararini yerel model kuraliyla ezmesini engeller. Terminal 117 tum kararlari dogrudan API'den aldigi icin bu ayar daha sonra kapatilabilir.")
                ]),
            Define<MikroWriteRoutingOptions>(
                MikroWriteRoutingOptions.SectionName,
                "Mikro Yazim Yontemi",
                "Her belge turunun dogrudan veritabani veya Mikro API uzerinden yazilacagini belirler.",
                "Mikro Yazim",
                "Kritik",
                true,
                baselineConfiguration,
                _ => { },
                BuildMikroRoutingFields()),
            Define<DatabaseMonitoringOptions>(
                DatabaseMonitoringOptions.SectionName,
                "Veritabani Izleme",
                "SQL izleme, olay esikleri, saklama ve guvenli yazma uzlastirma periyotlarini yonetir.",
                "Izleme",
                "Orta",
                false,
                baselineConfiguration,
                ValidateDatabaseMonitoring,
                [
                    Bool("enabled", "Izleme etkin", description: "SQL bloklama, uzun sorgu ve acik transaction izlemesini acar."),
                    Number("collectionIntervalSeconds", "Toplama araligi (sn)", 5, 3600, "Veritabani durumunun kac saniyede bir toplanacagini belirler."),
                    Number("uiRefreshSeconds", "Ekran yenileme (sn)", 5, 300, "Veritabani izleme ekraninin onerilen yenileme araligidir."),
                    Number("blockingThresholdSeconds", "Bloklama esigi (sn)", 1, 3600, "Bu sureyi asan SQL bloklamalari olay olarak kaydedilir."),
                    Number("longRunningThresholdSeconds", "Uzun sorgu esigi (sn)", 1, 7200, "Bu sureyi asan sorgular uzun sorgu kabul edilir."),
                    Number("criticalPhysicalReads", "Kritik fiziksel okuma", 1, 1000000000, "Diskten yapilan fiziksel okuma bu degeri asarsa sorgu kritik kabul edilir."),
                    Number("criticalLogicalReads", "Kritik mantiksal okuma", 1, 5000000000, "SQL bellek okumalari bu degeri asarsa sorgu kritik kabul edilir."),
                    Number("openTransactionThresholdSeconds", "Acik transaction esigi (sn)", 1, 7200, "Bu sureyi asan acik transaction kayitlari uyarilir."),
                    Number("retentionHours", "Olay saklama (saat)", 1, 8760, "Izleme olaylarinin Auth DB'de kac saat saklanacagini belirler."),
                    Number("maxIncidentCount", "Azami olay kaydi", 100, 1000000, "Saklanacak en fazla izleme olayi sayisidir."),
                    Number("sqlTextMaxLength", "SQL metni azami uzunluk", 100, 16000, "Olay kaydinda tutulacak SQL metninin azami karakter sayisidir."),
                    Number("commandTimeoutSeconds", "Izleme sorgusu zaman asimi", 1, 60, "Izleme sorgusu bu sureyi asarsa veritabanini yormamak icin iptal edilir."),
                    Bool("safeWriteReconciliationEnabled", "Guvenli yazma uzlastirma", description: "Sonucu belirsiz guvenli yazmalari Mikro kayitlariyla uzlastirir."),
                    Number("safeWriteReconciliationIntervalSeconds", "Uzlastirma araligi (sn)", 5, 3600, "Guvenli yazma uzlastirmasinin calisma araligidir."),
                    Number("safeWriteReconciliationBatchSize", "Uzlastirma paket boyutu", 1, 1000, "Her turda kontrol edilecek guvenli yazma kaydi sayisidir."),
                    Bool("safeWriteUnwrittenExpiryEnabled", "Yazilmamis eski istekleri kapat", description: "Yalniz tekrar denemeye uygun basarisiz teknik istekleri, sonraki durum kontrolunde Mikro'da belge bulunmadigi yeniden dogrulanirsa kapatir. Belirsiz islemler ve gonderilmemis taslaklar korunur. SQL izleme anahtarindan bagimsizdir."),
                    Number("safeWriteUnwrittenExpiryHours", "Yazilmamis istek bekleme suresi (saat)", 1, 720, "Varsayilan 24 saattir; ilk sunucu kaydindan hesaplanir. Tekrar durum sorgulanmasi sureyi uzatmaz. Mikro belgeleri ve takip gecmisi silinmez.")
                ]),
            Define<DocumentFlowTrackingOptions>(
                DocumentFlowTrackingOptions.SectionName,
                "Belge Akis Takibi",
                "API tarafinda olusan belge adimlarinin Auth DB'ye kaydedilmesini acar veya kapatir.",
                "Operasyon",
                "Orta",
                false,
                baselineConfiguration,
                _ => { },
                [Bool("enabled", "Belge akis takibi etkin", description: "API belge adimlarini operasyon gecmisi icin Auth DB'ye kaydeder. Kapatmak Mikro islemini durdurmaz fakat takip gecmisini eksiltir.")]),
            Define<EDespatchRuntimeOptions>(
                EDespatchRuntimeOptions.SectionName,
                "E-Irsaliye Gonderim Modu",
                "E-irsaliyenin Auth DB destekli kalici kuyrukla veya ayni istek icinde dogrudan gonderilmesini yonetir.",
                "E-Belge",
                "Kritik",
                true,
                baselineConfiguration,
                ValidateEDespatchRuntime,
                [
                    Select("submissionMode", "Gonderim modu", [
                        Option(EDespatchSubmissionModes.Durable, "Dayanikli (Auth DB + worker)"),
                        Option(EDespatchSubmissionModes.Direct, "Dogrudan (Auth DB bagimsiz)")
                    ], true,
                    "Durable onerilen ve varsayilan moddur: gonderimi Auth DB'ye kaydeder, worker Mikro isaretlemesini tamamlar. " +
                    "Direct eski senkron akis gibi Uyumsoft gonderimi ve Mikro guncellemesini ayni istekte yapar; Auth DB ve worker kurtarmasi yoktur. " +
                    "Direct'e gecmeden once bekleyen Durable kayit bulunmadigini kontrol edin.")
                ]),
            Define<SuggestedWarehouseOrderOptions>(
                SuggestedWarehouseOrderOptions.SectionName,
                "Onerilen Depo Siparisleri",
                "Acik gelen siparislerin oneriden dusulmesi icin guvenilen kaynak depolari yonetir.",
                "Siparis",
                "Orta",
                false,
                baselineConfiguration,
                ValidateSuggestedWarehouse,
                [
                    Bool("openIncomingOrderDeduction.enabled", "Acik gelen siparisi dus", description: "Guvenilen kaynak depolardan gelen acik siparisleri yeni oneriden duser."),
                    NumberList("openIncomingOrderDeduction.trustedSourceWarehouseNos", "Guvenilen kaynak depolar", "Acik siparisleri oneriden dusulecek kaynak depo numaralarini virgulle ayirin.")
                ]),
            Define<SuggestedCompanyOrderOptions>(
                SuggestedCompanyOrderOptions.SectionName,
                "Onerilen Firma Siparisleri",
                "Acik verilen siparislerin oneriden dusulmesi icin guvenilen tedarikcileri yonetir.",
                "Siparis",
                "Orta",
                false,
                baselineConfiguration,
                ValidateSuggestedCompany,
                [
                    Bool("openIssuedOrderDeduction.enabled", "Acik verilen siparisi dus", description: "Guvenilen tedarikcilere verilmis acik siparisleri yeni oneriden duser."),
                    StringList("openIssuedOrderDeduction.trustedSupplierCodes", "Guvenilen tedarikci kodlari", "Acik siparisleri oneriden dusulecek cari kodlarini virgulle ayirin.")
                ]),
            Define<InvoiceViewingAutomaticSynchronizationOptions>(
                InvoiceViewingAutomaticSynchronizationOptions.SectionName,
                "Fatura Otomatik Senkronizasyonu",
                "Gelen e-fatura listesinin otomatik yenileme zamanlarini yonetir.",
                "Fatura",
                "Orta",
                false,
                baselineConfiguration,
                ValidateInvoiceSynchronization,
                [
                    Bool("enabled", "Otomatik senkronizasyon", description: "Gelen e-fatura listesinin zamanlanmis yenilenmesini acar."),
                    Text("startTime", "Baslangic saati", "Otomatik calismanin baslayacagi saat (HH:mm)."),
                    Text("endTime", "Bitis saati", "Otomatik calismanin bitecegi saat (HH:mm)."),
                    Number("intervalMinutes", "Calisma araligi (dk)", 5, 1440, "Baslangic ve bitis saatleri arasinda kac dakikada bir calisacagini belirler."),
                    Bool("runAtEndTime", "Bitis saatinde de calistir", description: "Periyoda denk gelmese bile bitis saatinde son bir senkronizasyon yapar."),
                    Bool("includeStatuses", "Durumlari da yenile", description: "Listeyle birlikte e-fatura durum bilgilerini de dis servisten yeniler; istek yukunu artirabilir."),
                    Number("triggerWindowMinutes", "Tetikleme penceresi (dk)", 1, 60, "Worker gec calisirsa planlanan gorevin kac dakika icinde yine tetiklenebilecegini belirler."),
                    Number("pollIntervalSeconds", "Kontrol araligi (sn)", 10, 600, "Worker'in calisma zamani geldi mi diye kontrol etme araligidir.")
                ]),
            Define<MikroApiWriteAuditOptions>(
                MikroApiWriteAuditOptions.SectionName,
                "Mikro API Yazma Denetimi",
                "Mikro API yazma audit ve uzlastirma davranisini yonetir.",
                "Guvenli Yazma",
                "Yuksek",
                true,
                baselineConfiguration,
                ValidateMikroAudit,
                [
                    Bool("enabled", "Audit etkin", description: "Mikro API yazma isteklerini ve sonuclarini denetim kaydina alir."),
                    Number("maxResponseLength", "Azami cevap uzunlugu", 100, 100000, "Audit tablosunda saklanacak Mikro API cevabinin azami karakter sayisidir."),
                    Number("persistenceTimeoutSeconds", "Kayit zaman asimi (sn)", 1, 120, "Audit kaydinin yazilmasi icin beklenecek azami suredir."),
                    Bool("reconciliationEnabled", "Uzlastirma etkin", description: "Sonucu belirsiz Mikro API yazmalarini arka planda tekrar kontrol eder."),
                    Number("reconciliationIntervalSeconds", "Uzlastirma araligi (sn)", 10, 86400, "Mikro API uzlastirma worker'inin calisma araligidir."),
                    Number("stalePendingAfterSeconds", "Bekleyen kayit eskime suresi (sn)", 30, 604800, "Bu sureyi asan Pending kayitlar uzlastirmaya uygun kabul edilir."),
                    Number("reconciliationBatchSize", "Uzlastirma paket boyutu", 1, 1000, "Her turda kontrol edilecek Mikro API audit kaydi sayisidir.")
                ])
        };

        return new ApiRuntimeSettingsCatalog(definitions);
    }

    private static ApiRuntimeSettingDefinition Define<T>(
        string sectionName,
        string displayName,
        string description,
        string category,
        string riskLevel,
        bool isCritical,
        IConfiguration baselineConfiguration,
        Action<T> validate,
        IReadOnlyCollection<ApiRuntimeSettingFieldDto> fields)
        where T : class, new()
    {
        var baseline = baselineConfiguration.GetSection(sectionName).Get<T>() ?? new T();
        validate(baseline);
        var defaultJson = JsonSerializer.Serialize(baseline, JsonOptions);

        return new ApiRuntimeSettingDefinition(
            sectionName,
            displayName,
            description,
            category,
            riskLevel,
            isCritical,
            defaultJson,
            fields,
            configuration => ApiRuntimeConfigurationBinder.Read<T>(configuration, sectionName),
            valueJson =>
            {
                try
                {
                    var value = JsonSerializer.Deserialize<T>(valueJson, JsonOptions)
                                ?? throw new ArgumentException("Ayar JSON degeri okunamadi.");
                    validate(value);
                    return JsonSerializer.Serialize(value, JsonOptions);
                }
                catch (JsonException exception)
                {
                    throw new ArgumentException(
                        "Ayar degeri beklenen sozlesmeyle uyumlu degil. Bilinmeyen veya hatali alanlari kontrol edin.",
                        nameof(valueJson),
                        exception);
                }
            });
    }

    private static IReadOnlyCollection<ApiRuntimeSettingFieldDto> BuildMikroRoutingFields()
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["inventoryCount"] = "Sayim sonucu",
            ["issuedWarehouseOrder"] = "Verilen depo siparisi",
            ["warehouseOrderSentFlag"] = "Depo siparisi gonderildi isareti",
            ["issuedCompanyOrder"] = "Verilen firma siparisi",
            ["companyOrderSentFlag"] = "Firma siparisi gonderildi isareti",
            ["stockReceipt"] = "Stok girisi ve zayiat",
            ["virman"] = "Virman",
            ["interWarehouseShipment"] = "Depolar arasi sevk",
            ["warehouseReturn"] = "Depo iadesi",
            ["companyMovement"] = "Firma hareketi",
            ["companyReceiving"] = "Firma mal kabul",
            ["warehouseReceivingAcceptance"] = "Depo mal kabul",
            ["warehouseShippingUpdate"] = "Depo sevk guncelleme",
            ["greenGrocerOrderDelete"] = "Manav siparis silme",
            ["microDocumentEditing"] = "Mikro evrak duzenleme",
            ["greenGrocerOperations"] = "Manav operasyonlari",
            ["productDistribution"] = "Urun dagilimi",
            ["productDistributionStockUpdate"] = "Urun dagilimi stok guncelleme",
            ["invoiceSendingMarkAsSent"] = "Fatura gonderildi isareti",
            ["invoiceReturnReference"] = "Fatura iade referansi",
            ["eDespatchMarkAsSent"] = "E-irsaliye gonderildi isareti",
            ["greenGrocerGoodsReceipt"] = "Manav mal kabul",
            ["posAccountingSlip"] = "POS muhasebe fisi",
            ["axataDynamicCensus"] = "AXATA dinamik sayim"
        };

        var options = new[]
        {
            Option(nameof(MikroWriteMode.Database), "Veritabani"),
            Option(nameof(MikroWriteMode.MikroApi), "Mikro API"),
            Option(nameof(MikroWriteMode.DualShadow), "Cift yazim / golge")
        };

        return labels.Select(item => Select(
            item.Key,
            item.Value,
            options,
            true,
            "Bu islem icin Mikro yazim kanalini belirler. Veritabani mevcut kontrollu writer'i, Mikro API servis yazimini, Cift yazim / golge ise kontrollu karsilastirma akisini kullanir."))
            .ToArray();
    }

    private static void ValidateGreenGrocer(GreenGrocerProductCaseOptions value)
    {
        var modes = new[] { GreenGrocerWorkflowModes.Disabled, GreenGrocerWorkflowModes.CaseRequestReference,
            GreenGrocerWorkflowModes.CaseToEstimatedQuantity, GreenGrocerWorkflowModes.LinkedQuantity };
        Require(modes.Contains(value.WorkflowMode, StringComparer.OrdinalIgnoreCase), "Gecersiz manav calisma asamasi.");
        Require(value.SourceWarehouseNo is > 0 and <= 9999, "Manav kaynak depo 1-9999 arasinda olmalidir.");
        Require(value.DefaultOverDeliveryTolerancePercent is >= 0 and <= 500, "Fazla sevk toleransi 0-500 arasinda olmalidir.");
        Require(value.SevereOverDeliveryMultiplier is >= 1 and <= 20, "Kritik fazla sevk carpani 1-20 arasinda olmalidir.");
        Require(!value.OrderLinkingEnabled || string.Equals(value.WorkflowMode, GreenGrocerWorkflowModes.LinkedQuantity, StringComparison.OrdinalIgnoreCase),
            "Mikro siparis baglantisi yalniz LinkedQuantity asamasinda acilabilir.");
    }

    private static void ValidateBatching(MikroWriteBatchingOptions value)
    {
        Require(value.MovementExtraBulkThreshold >= 1, "Toplu yazma için ek satır sayısı en az 1 olmalıdır.");
        Require(value.BulkCopyTimeoutSeconds is >= 30 and <= 1800, "Yazim zaman asimi 30-1800 saniye arasinda olmalidir.");
        Require(value.LockWaitTimeoutSeconds is >= 5 and <= 300, "Kilit bekleme siniri 5-300 saniye arasinda olmalidir.");
        Require(value.StockMovementWriteCoordinationTimeoutSeconds is >= 5 and <= 300, "Ortak yazim kuyrugu bekleme siniri 5-300 saniye arasinda olmalidir.");
        Require(value.ReceivingFirstWriteTimeoutSeconds is 0 or (>= 3 and <= 30),
            "Depo kabul ilk yazma süresi kapalı (0) veya 3-30 saniye olmalıdır.");
    }

    private static void ValidateCompanyReceivingRules(CompanyReceivingRulesOptions value)
    {
        Require(
            CompanyReceivingModelWarehouseValidationModes.IsValid(value.ModelWarehouseValidationMode),
            "Firma mal kabul model-depo kontrol modu Disabled, Warn veya Enforce olmalidir.");
        Require(
            (value.BranchAllowedModelCodes ?? [])
                .Select(item => item?.Trim())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Any(),
            "Subede izinli en az bir firma mal kabul model kodu tanimlanmalidir.");
    }

    private static void ValidateEDespatchRuntime(EDespatchRuntimeOptions value)
    {
        Require(
            string.Equals(value.SubmissionMode, EDespatchSubmissionModes.Durable, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value.SubmissionMode, EDespatchSubmissionModes.Direct, StringComparison.OrdinalIgnoreCase),
            "E-irsaliye gonderim modu Durable veya Direct olmalidir.");
    }

    private static void ValidateDatabaseMonitoring(DatabaseMonitoringOptions value)
    {
        Require(value.CollectionIntervalSeconds is >= 5 and <= 3600, "Toplama araligi 5-3600 saniye arasinda olmalidir.");
        Require(value.UiRefreshSeconds is >= 5 and <= 300, "Ekran yenileme araligi 5-300 saniye arasinda olmalidir.");
        Require(value.CommandTimeoutSeconds is >= 1 and <= 60, "Izleme sorgusu zaman asimi 1-60 saniye arasinda olmalidir.");
        Require(value.RetentionHours is >= 1 and <= 8760, "Saklama suresi 1-8760 saat arasinda olmalidir.");
        Require(value.MaxIncidentCount is >= 100 and <= 1_000_000, "Azami olay sayisi 100-1000000 arasinda olmalidir.");
        Require(value.SafeWriteReconciliationBatchSize is >= 1 and <= 1000, "Uzlastirma paket boyutu 1-1000 arasinda olmalidir.");
        Require(value.SafeWriteUnwrittenExpiryHours is >= 1 and <= 720, "Yazilmamis istek bekleme suresi 1-720 saat arasinda olmalidir.");
    }

    private static void ValidateSuggestedWarehouse(SuggestedWarehouseOrderOptions value) =>
        Require(value.OpenIncomingOrderDeduction.TrustedSourceWarehouseNos.All(item => item is > 0 and <= 9999),
            "Guvenilen kaynak depo numaralari 1-9999 arasinda olmalidir.");

    private static void ValidateSuggestedCompany(SuggestedCompanyOrderOptions value) =>
        Require(value.OpenIssuedOrderDeduction.TrustedSupplierCodes.All(item => !string.IsNullOrWhiteSpace(item) && item.Length <= 50),
            "Tedarikci kodlari bos olamaz ve 50 karakteri gecemez.");

    private static void ValidateInvoiceSynchronization(InvoiceViewingAutomaticSynchronizationOptions value)
    {
        Require(TimeOnly.TryParse(value.StartTime, out _), "Baslangic saati HH:mm biciminde olmalidir.");
        Require(TimeOnly.TryParse(value.EndTime, out _), "Bitis saati HH:mm biciminde olmalidir.");
        Require(value.IntervalMinutes is >= 5 and <= 1440, "Senkronizasyon araligi 5-1440 dakika arasinda olmalidir.");
        Require(value.PollIntervalSeconds is >= 10 and <= 600, "Kontrol araligi 10-600 saniye arasinda olmalidir.");
    }

    private static void ValidateMikroAudit(MikroApiWriteAuditOptions value)
    {
        Require(value.MaxResponseLength is >= 100 and <= 100_000, "Azami cevap uzunlugu 100-100000 arasinda olmalidir.");
        Require(value.PersistenceTimeoutSeconds is >= 1 and <= 120, "Kayit zaman asimi 1-120 saniye arasinda olmalidir.");
        Require(value.ReconciliationBatchSize is >= 1 and <= 1000, "Uzlastirma paket boyutu 1-1000 arasinda olmalidir.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }

    private static ApiRuntimeSettingFieldDto Bool(
        string path,
        string label,
        bool critical = false,
        string? description = null) =>
        new(path, label, "boolean", description, IsCritical: critical);
    private static ApiRuntimeSettingFieldDto Number(
        string path,
        string label,
        double minimum,
        double maximum,
        string? description = null,
        bool critical = false) =>
        new(path, label, "number", description, minimum, maximum, IsCritical: critical);
    private static ApiRuntimeSettingFieldDto Text(string path, string label, string? description = null) =>
        new(path, label, "text", description);
    private static ApiRuntimeSettingFieldDto NumberList(string path, string label, string? description = null) =>
        new(path, label, "number-list", description);
    private static ApiRuntimeSettingFieldDto StringList(string path, string label, string? description = null) =>
        new(path, label, "string-list", description);
    private static ApiRuntimeSettingFieldDto Select(
        string path,
        string label,
        IReadOnlyCollection<ApiRuntimeSettingOptionDto> options,
        bool critical = false,
        string? description = null) =>
        new(path, label, "select", description, Options: options, IsCritical: critical);
    private static ApiRuntimeSettingOptionDto Option(string value, string label) => new(value, label);
}

internal sealed record ApiRuntimeSettingDefinition(
    string SectionName,
    string DisplayName,
    string Description,
    string Category,
    string RiskLevel,
    bool IsCritical,
    string DefaultJson,
    IReadOnlyCollection<ApiRuntimeSettingFieldDto> Fields,
    Func<IConfiguration, object> ReadEffectiveValue,
    Func<string, string> NormalizeAndValidate);
