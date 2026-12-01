using System.Text.Json;
using System.Text.Json.Serialization;
using FurpaMerkezApi.Application.Modules.AyarIslemleri.ApiAyarlari;
using FurpaMerkezApi.Application.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Application.Modules.OperasyonIslemleri.BelgeAkisTakibi;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.Modules.Common;
using FurpaMerkezApi.Infrastructure.Modules.FaturaIslemleri.FaturaGoruntuleme;
using FurpaMerkezApi.Infrastructure.Modules.GreenGrocer.ProductCases;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenDepoSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.OnerilenFirmaSiparisleri.List;
using FurpaMerkezApi.Infrastructure.Services.MikroApi;
using Microsoft.Extensions.Configuration;

namespace FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.ApiAyarlari;

public sealed class ApiRuntimeSettingsCatalog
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
                    Bool("enabled", "Manav kasa akisi etkin"),
                    Select("workflowMode", "Calisma asamasi", [
                        Option(GreenGrocerWorkflowModes.Disabled, "Kapali"),
                        Option(GreenGrocerWorkflowModes.CaseRequestReference, "Kasa talebi referansi"),
                        Option(GreenGrocerWorkflowModes.CaseToEstimatedQuantity, "Kasa talebini tahmini miktara cevir"),
                        Option(GreenGrocerWorkflowModes.LinkedQuantity, "Mikro siparis baglantili miktar")
                    ], true),
                    Bool("orderLinkingEnabled", "Mikro siparis baglantisi", true),
                    Bool("requireOrderUserManualApproval", "Sipariste manuel onay zorunlu"),
                    Bool("authDbProfileStorageEnabled", "Auth DB profil depolama"),
                    Bool("authDbTrackingEnabled", "Auth DB siparis ve sevk takibi"),
                    Number("sourceWarehouseNo", "Manav kaynak depo", 1, 9999),
                    Number("defaultOverDeliveryTolerancePercent", "Fazla sevk toleransi (%)", 0, 500),
                    Number("severeOverDeliveryMultiplier", "Kritik fazla sevk carpani", 1, 20)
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
                    Bool("interWarehouseShipmentEnabled", "Depolar arasi sevk"),
                    Bool("warehouseReturnEnabled", "Depo iadesi"),
                    Bool("companyReceivingEnabled", "Firma mal kabul"),
                    Bool("companyReturnEnabled", "Firma iadesi"),
                    Bool("stockReceiptEnabled", "Stok giris ve zayiat"),
                    Bool("virmanEnabled", "Virman"),
                    Bool("axataEnabled", "AXATA aktarimlari"),
                    Bool("greenGrocerReceivingEnabled", "Manav mal kabul"),
                    Number("bulkCopyTimeoutSeconds", "Yazim zaman asimi (sn)", 30, 1800)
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
                    Bool("enabled", "Izleme etkin"),
                    Number("collectionIntervalSeconds", "Toplama araligi (sn)", 5, 3600),
                    Number("uiRefreshSeconds", "Ekran yenileme (sn)", 5, 300),
                    Number("blockingThresholdSeconds", "Bloklama esigi (sn)", 1, 3600),
                    Number("longRunningThresholdSeconds", "Uzun sorgu esigi (sn)", 1, 7200),
                    Number("criticalPhysicalReads", "Kritik fiziksel okuma", 1, 1000000000),
                    Number("criticalLogicalReads", "Kritik mantiksal okuma", 1, 5000000000),
                    Number("openTransactionThresholdSeconds", "Acik transaction esigi (sn)", 1, 7200),
                    Number("retentionHours", "Olay saklama (saat)", 1, 8760),
                    Number("maxIncidentCount", "Azami olay kaydi", 100, 1000000),
                    Number("sqlTextMaxLength", "SQL metni azami uzunluk", 100, 16000),
                    Number("commandTimeoutSeconds", "Izleme sorgusu zaman asimi", 1, 60),
                    Bool("safeWriteReconciliationEnabled", "Guvenli yazma uzlastirma"),
                    Number("safeWriteReconciliationIntervalSeconds", "Uzlastirma araligi (sn)", 5, 3600),
                    Number("safeWriteReconciliationBatchSize", "Uzlastirma paket boyutu", 1, 1000)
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
                [Bool("enabled", "Belge akis takibi etkin")]),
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
                    Bool("openIncomingOrderDeduction.enabled", "Acik gelen siparisi dus"),
                    NumberList("openIncomingOrderDeduction.trustedSourceWarehouseNos", "Guvenilen kaynak depolar")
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
                    Bool("openIssuedOrderDeduction.enabled", "Acik verilen siparisi dus"),
                    StringList("openIssuedOrderDeduction.trustedSupplierCodes", "Guvenilen tedarikci kodlari")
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
                    Bool("enabled", "Otomatik senkronizasyon"),
                    Text("startTime", "Baslangic saati", "HH:mm"),
                    Text("endTime", "Bitis saati", "HH:mm"),
                    Number("intervalMinutes", "Calisma araligi (dk)", 5, 1440),
                    Bool("runAtEndTime", "Bitis saatinde de calistir"),
                    Bool("includeStatuses", "Durumlari da yenile"),
                    Number("triggerWindowMinutes", "Tetikleme penceresi (dk)", 1, 60),
                    Number("pollIntervalSeconds", "Kontrol araligi (sn)", 10, 600)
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
                    Bool("enabled", "Audit etkin"),
                    Number("maxResponseLength", "Azami cevap uzunlugu", 100, 100000),
                    Number("persistenceTimeoutSeconds", "Kayit zaman asimi (sn)", 1, 120),
                    Bool("reconciliationEnabled", "Uzlastirma etkin"),
                    Number("reconciliationIntervalSeconds", "Uzlastirma araligi (sn)", 10, 86400),
                    Number("stalePendingAfterSeconds", "Bekleyen kayit eskime suresi (sn)", 30, 604800),
                    Number("reconciliationBatchSize", "Uzlastirma paket boyutu", 1, 1000)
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
            configuration => configuration.GetSection(sectionName).Get<T>() ?? new T(),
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

        return labels.Select(item => Select(item.Key, item.Value, options, true)).ToArray();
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

    private static void ValidateBatching(MikroWriteBatchingOptions value) =>
        Require(value.BulkCopyTimeoutSeconds is >= 30 and <= 1800, "Yazim zaman asimi 30-1800 saniye arasinda olmalidir.");

    private static void ValidateDatabaseMonitoring(DatabaseMonitoringOptions value)
    {
        Require(value.CollectionIntervalSeconds is >= 5 and <= 3600, "Toplama araligi 5-3600 saniye arasinda olmalidir.");
        Require(value.UiRefreshSeconds is >= 5 and <= 300, "Ekran yenileme araligi 5-300 saniye arasinda olmalidir.");
        Require(value.CommandTimeoutSeconds is >= 1 and <= 60, "Izleme sorgusu zaman asimi 1-60 saniye arasinda olmalidir.");
        Require(value.RetentionHours is >= 1 and <= 8760, "Saklama suresi 1-8760 saat arasinda olmalidir.");
        Require(value.MaxIncidentCount is >= 100 and <= 1_000_000, "Azami olay sayisi 100-1000000 arasinda olmalidir.");
        Require(value.SafeWriteReconciliationBatchSize is >= 1 and <= 1000, "Uzlastirma paket boyutu 1-1000 arasinda olmalidir.");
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

    private static ApiRuntimeSettingFieldDto Bool(string path, string label, bool critical = false) =>
        new(path, label, "boolean", IsCritical: critical);
    private static ApiRuntimeSettingFieldDto Number(string path, string label, double minimum, double maximum, bool critical = false) =>
        new(path, label, "number", Minimum: minimum, Maximum: maximum, IsCritical: critical);
    private static ApiRuntimeSettingFieldDto Text(string path, string label, string? description = null) =>
        new(path, label, "text", description);
    private static ApiRuntimeSettingFieldDto NumberList(string path, string label) => new(path, label, "number-list");
    private static ApiRuntimeSettingFieldDto StringList(string path, string label) => new(path, label, "string-list");
    private static ApiRuntimeSettingFieldDto Select(
        string path, string label, IReadOnlyCollection<ApiRuntimeSettingOptionDto> options, bool critical = false) =>
        new(path, label, "select", Options: options, IsCritical: critical);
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
