namespace FurpaMerkezApi.Application.Common.Errors;

public static class OperationConflictMessages
{
    public const string MikroWriteInProgress =
        "Kayit islemi halen devam ediyor. Yalniz bu taslagin Kaydet butonunu bekletin; ekrani veya Yeni Ekle islemini genel olarak kilitlemeyin. Formu degistirmeden ayni istek kimligiyle durum kontrolu yapin.";

    public const string MikroWriteQueueBusy =
        "Mikro yazma kuyrugu mesgul veya gecici veritabani hatasi sonrasi bu deneme guvenli sekilde geri alindi. Bu istege ait kalici kayit olusmadi. Yalniz bu taslagi bekletin ve ayni istek kimligiyle kisa bir sure sonra tekrar deneyin.";

    public const string MikroWriteOutcomeUnconfirmed =
        "Kaydin Mikro'ya yazilip yazilmadigi henuz kesinlestirilemedi. Bu taslak icin yeni kayit olusturmayin; ayni istek kimligiyle durum kontrolu yapin. Diger ekranlar ve yeni islemler kullanilmaya devam edebilir.";

    public const string MikroDocumentIncomplete =
        "Mikro'da bu istege ait belge satirlari gorunuyor ancak belge henuz tamamlanmadi. Yeni belge gondermeyin; ayni istek kimligiyle durum kontrolune devam edin.";

    public const string MikroDocumentContentMismatch =
        "Mikro'daki belge ile gonderilen kaydin satirlari eslesmiyor. Yalniz bu kaydi tekrar gondermeyin ve yetkili incelemesine alin; modulun diger islemlerini kilitlemeyin.";

    public const string MikroDocumentIdentityConflict =
        "Bu seri ve sıra numarası Mikro’da zaten kullanılıyor. Yeni kayıt oluşturulmadı. Belge daha önce kaydedilmediyse sıra numarasını değiştirmeden yeni bir seri girip tekrar deneyin.";

    public const string MikroDocumentAmbiguous =
        "Ayni seri ve sira birden fazla Mikro evrakiyla eslesti. Evrak tipi, cinsi, iade durumu, depo veya cari filtreleriyle aramayi daraltin.";

    public const string MikroOfficialDocumentAlreadyReceived =
        "Secilen cari ve resmi belge numarasiyla firma mal kabul kaydi zaten mevcut. Bu denemede yeni evrak yazimi baslamadi. Ikinci kaydi olusturmayin; mal kabul listesini yenileyip mevcut evraki kontrol edin.";

    public const string WarehouseOrderLineClosed =
        "Bagli depo siparisi satiri daha once kapatilmis. Yeni sevk yazimi baslamadi; siparis listesini yenileyip acik satirla yeniden deneyin.";

    public const string WarehouseReceivingEDespatchRequired =
        "Depo mal kabulu yapilamadi. Evrakin e-irsaliye gonderimi tamamlanmamis. Once e-irsaliyeyi gonderip belge durumunu yenileyin.";

    public const string CreateReferenceNotFound =
        "Kayitta kullanilan cari, siparis veya diger referans Mikro'da bulunamadi. Yeni evrak yazimi baslamadi; secimleri yenileyip kaydi duzeltin.";

    public const string MikroBusinessRuleRejected =
        "Mikro kaydi bir is kurali nedeniyle reddetti. Kalici evrak olusmadi; hata verilen alani duzeltip ayni taslagi yeniden kaydedin.";

    public const string SafeWriteValidationRejected =
        "Kayit, Mikro yazimi baslamadan once veri dogrulamasinda reddedildi. Hata verilen alanlari duzeltip yeni bir kayit istegi gonderin.";

    public const string ClientRequestPayloadMismatch =
        "Ayni istek kimligi farkli bir kayit icerigiyle kullanilmis. Bekleyen kaydi degistirmeyin; yalniz gercekten yeni bir islem baslatacaksaniz yeni kayit olusturun.";

    public const string SafeWriteRetryAllowed =
        "Mikro'da bu istege ait belge bulunmadigi salt-okuma kontroluyle kesinlestirildi. Yalniz saklanan ayni payload ve ayni istek kimligiyle guvenli tekrar denenebilir.";

    public const string SafeWriteCancelled =
        "Bekleyen kayit yetkili incelemesiyle iptal edildi. Bu istek kimligiyle yeniden gonderim yapilmaz; cihazdaki bekleyen kayit temizlenebilir.";

    public const string SafeWriteUnwrittenExpired =
        "Bekleme suresi dolan basarisiz istegin Mikro'da belge olusturmadigi yeniden kontrol edildi. Yalniz teknik bekleyen kayit kapatildi; mevcut evraklar ve taslaklar silinmedi. Bu istek kimligiyle yeniden gonderim yapilmaz.";

    public static string? Resolve(string? errorCode, string? fallbackMessage = null) =>
        errorCode switch
        {
            OperationConflictErrorCodes.MikroWriteInProgress => MikroWriteInProgress,
            OperationConflictErrorCodes.MikroWriteQueueBusy => MikroWriteQueueBusy,
            OperationConflictErrorCodes.MikroWriteOutcomeUnconfirmed => MikroWriteOutcomeUnconfirmed,
            OperationConflictErrorCodes.MikroDocumentIncomplete => MikroDocumentIncomplete,
            OperationConflictErrorCodes.MikroDocumentContentMismatch => MikroDocumentContentMismatch,
            OperationConflictErrorCodes.MikroDocumentIdentityConflict => MikroDocumentIdentityConflict,
            OperationConflictErrorCodes.MikroDocumentAmbiguous => MikroDocumentAmbiguous,
            OperationConflictErrorCodes.MikroOfficialDocumentAlreadyReceived => MikroOfficialDocumentAlreadyReceived,
            OperationConflictErrorCodes.WarehouseOrderLineClosed => WarehouseOrderLineClosed,
            OperationConflictErrorCodes.WarehouseReceivingEDespatchRequired => WarehouseReceivingEDespatchRequired,
            OperationConflictErrorCodes.CreateReferenceNotFound => CreateReferenceNotFound,
            OperationConflictErrorCodes.MikroBusinessRuleRejected => MikroBusinessRuleRejected,
            OperationConflictErrorCodes.SafeWriteValidationRejected => SafeWriteValidationRejected,
            OperationConflictErrorCodes.ClientRequestPayloadMismatch => ClientRequestPayloadMismatch,
            OperationConflictErrorCodes.SafeWriteRetryAllowed => SafeWriteRetryAllowed,
            OperationConflictErrorCodes.SafeWriteCancelled => SafeWriteCancelled,
            OperationConflictErrorCodes.SafeWriteUnwrittenExpired => SafeWriteUnwrittenExpired,
            _ => fallbackMessage
        };
}
