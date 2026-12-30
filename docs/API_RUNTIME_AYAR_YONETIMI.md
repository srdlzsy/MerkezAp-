# API Runtime Ayar Yonetimi

## Amac

Veritabani Izleme ve tum arka plan servislerinin saglik takibi icin:
[Veritabani Izleme ve Worker Sagligi](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/VERITABANI_IZLEME_VE_WORKER_SAGLIGI.md).

`Ayar Islemleri > API Ayarlari` ekrani, IIS tarafindaki operasyonel ayarlarin kontrollu bir bolumunu Auth DB uzerinden yonetir. Baglanti ve guvenlik sirlarini degistirmez.

Calisma sirasi:

1. API once `appsettings.json` ve ortam dosyasini okur.
2. Auth DB'deki aktif `api_runtime_settings` kayitlari en son override katmani olarak eklenir.
3. DB'de bolum kaydi yoksa dosya degeri kullanilir.
4. Kayit veya sifirlama sonrasinda mevcut instance hemen, diger IIS instance'lari en gec 10 saniye icinde ayari yeniler.
5. `IOptionsMonitor<T>` kullanan servisler yeni degeri API restart'i olmadan alir.

Yenileme basarisiz olursa API son etkin degerleri korur. Ayar DB'ye kaydedilmis
olmasina ragmen instance'a uygulanamadiysa kaydetme/sifirlama istegi
`409 API_RUNTIME_SETTING_REFRESH_PENDING` doner. Bu mesaj yeniden kaydetme
talebi degildir: worker'in sonraki 10 saniyelik yenilemesini bekleyip ekrani
yenileyin; etkin degeri kontrol edin. Yenilemede degisiklik bulunmamasi hata
sayilmaz. Worker yenileme hatasini ilk olustugunda loglar.

## Yonetilebilir Bolumler

- `GreenGrocerProductCases`
- `MikroWriteBatching`
- `CompanyReceivingRules`
- `MikroWriteRouting`
- `DatabaseMonitoring`
- `DocumentFlowTracking`
- `EDespatchRuntime`
- `SuggestedWarehouseOrders`
- `SuggestedCompanyOrders`
- `FaturaGoruntuleme:AutomaticSynchronization`
- `MikroApiWriteAudit`
- `Hks`
- `TrendyolGo` (yalniz beyaz listedeki operasyonel alanlar)

Bu liste kod tarafinda beyaz listedir. UI'dan key eklenemez. Her bolum guclu tipe cevrilir ve alan/aralik/iliski dogrulamasindan gecmeden kaydedilemez.

### Trendyol Go Calisma Ayarlari

`Trendyol Go Calisma Ayarlari` kritik ayar yetkisi gerektirir. `BranchPosPriceSync`
altindaki IP/port, veritabani/kullanici adi, paralellik, baglanti/komut zaman
asimlari, deneme siniri ve ortak sube beklemesi burada degistirilir. Depo-IP
eslestirmeleri JSON yerine satir bazli alanlarla girilir. Ayni bolumde API
etkinligi, onizleme ve batch takip periyotlari ile online sube toplu hedef
filtresi vardir. Trendyol yazimlari sabit 1000 urunluk paketlerle devam eder.

`managementStorageEnabled` (varsayilan `true`) sekiz yonetim/eslestirme
tablosunun kullanimini yonetir. Kapatilinca ayarlar dosyadan alinir;
DB istisnalari ve ogrenilmis barkodlar kullanilmaz. **Batch takip ve kasa
aktarim kuyruklari kapanmaz**; bu iki tablo operasyon guvencesi icin zorunludur.
Genel kimlik/yetki ve API ayar tablolari da gereklidir. Gecis oncesi dosyadaki
`TrendyolGo:Stores`, POS etkinligi ve katalog kurallarini dogrulayin.

`queueMaintenance` yalniz basarili aktarim gecmisini temizler. Varsayilanlar
`enabled=true`, `historyRetentionDays=30`, `batchSize=100`, `intervalMinutes=10`.
Basarili urun JSON'lari kucuk ozetlere donusur; eski basarili gecmis sureli
tutulur. Bekleyen/islenen/hatali/kismi basarili isler silinmez. Bakimi
kapatmak kasaya yazimi etkilemez. Ayrintilar:
[Trendyol Go Entegrasyonu](TRENDYOL_GO_ENTEGRASYONU.md).

Kalici modda fiyat listesi, odeme plani, stok esigi/ozet tablosu, kasa aktarimi ac/kapat,
magaza ve marka/kategori eslestirmeleri zaten `Trendyol Go > Yonetim`
ekraninda DB'den yonetilir; bu degerler buraya ikinci kez tasinmamistir.
Parola/API anahtari/token ve upstream URL/satici kimligi bu beyaz listede
yoktur. Bunlarin JSON ile eklenmesi de reddedilir; audit'e kaydedilmez.

DB override aktifken IP listesi ve baslangic/hedef haric listeleri dosya
degerleriyle birlestirilmez. Bosaltma/silme gercekten uygulanir. Dosyaya
donuldugunde eski dosya degerleri yeniden etkinlesir; parolalar ve mevcut
magaza DB eslestirmeleri korunur. Aktif aktarim yarida kesilmez, yeni tur
guncel ayarlari kullanir. Yeni tablo veya migration gerekmez.

### Firma Mal Kabul Kurallari

`CompanyReceivingRules` bolumu firma mal kabulde model-depo kontrolunu
yonetir. Canli varsayilanlar:

| Alan | Varsayilan | Davranis |
|---|---|---|
| `modelWarehouseValidationMode` | `Enforce` | `Disabled` kontrolu kapatir, `Warn` yalniz uyarir, `Enforce` Mikro yazimindan once engeller. |
| `branchAllowedModelCodes` | `["99"]` | Subede dogrudan firma mal kabul edilebilecek modellerdir. Model `98` izinli degildir. |
| `allowRoutedProductsWithZeroAcceptance` | `true` | Kaynak depoya yonlendirilmis urunun subede yalniz irsaliye miktari dolu, fiili kabul `0` ve otomatik tam firma iadesiyle kaydedilmesine izin verir. `false` eski kati engelleme davranisina doner. |
| `legacyTerminalDecisionCompatibilityEnabled` | `true` | Terminal 116 ve daha eski surumlerin yerel model kontrolunun API kararini ezmesini engeller. Yalniz firma mal kabul arama/barkod yanitini uyarlar; Mikro modeli ve kaydetme kontrolu degismez. |

Kaynak depolar Mikro `DEPOLAR.dep_barkod_yazici_yolu` model haritasindan
dinamik bulunur. Degisiklik API restart'i gerektirmez ve migration kullanmaz.
Terminal 117 ve sonrasi `X-Furpa-Client-Version` basligi gonderir ve firma mal
kabul kararini yalniz API'nin `isUsableInOperation`, `operationDecisionCode` ve
`operationDecision` alanlarindan alir.

### Yazilmamis Bekleyen Isteklerin Kapatilmasi

`API Ayarlari > Veritabani Izleme` bolumunde:

| Alan | Varsayilan | Davranis |
|---|---:|---|
| `safeWriteUnwrittenExpiryEnabled` | `true` | Mikro'da yazilmadigi dogrulanmis eski teknik istekleri kapatir. Kapatilarak yeni otomatik iptaller durdurulabilir. |
| `safeWriteUnwrittenExpiryHours` | `24` | Ilk sunucu kaydindan itibaren bekleme suresi; 1-720 saat. Son durum kontrolu sureyi uzatmaz. |

Kural SQL izleme ve arka plan uzlastirma anahtarlarindan bagimsizdir. Yeni
worker veya tarama yoktur: mevcut durum sorgusu ya da ayni istegin tekrar
gonderimi sirasinda uygulanir. Yalniz `Failed`, `retryable=true` ve
`SAFE_WRITE_RETRY_ALLOWED` kayitlari adaydir. Kapatmadan once Mikro'da belge
olmadigi yeni salt-okuma sorgusuyla tekrar dogrulanir. Belge bulunursa mevcut
basarili sonuc doner; timeout, baglanti sorunu, kismi belge veya icerik
uyusmazliginda otomatik iptal yapilmaz. Es zamanli degisiklik revision
kontroluyle korunur ve tekrar durum kontrolu istenir.

Kapatma `Cancelled / SAFE_WRITE_UNWRITTEN_EXPIRED / ClearCancelled` doner.
Terminal ve Angular mevcut iptal sozlesmesiyle yalniz teknik bekleyen kaydi
temizler; normal taslaklar ve henuz gonderilmemis offline islemler kapsama
girmez. Auth DB kaydi/payload'i ve `AutoExpireUnwritten` inceleme gecmisi
saklanir; Mikro'dan hicbir evrak silinmez. Iptal edilen ayni istek kimligiyle
yeniden yazim baslatilmaz. Ayari kapatmak daha once iptal edilen istekleri
yeniden acmaz. Migration, yeni indeks veya zorunlu istemci guncellemesi yoktur.

## Sunucuda Kalan Ayarlar

Asagidaki ayarlar DB ekranina alinmaz:

- Connection stringler
- JWT secret ve API anahtarlari
- Servis kimlik bilgileri ve sifreler (Trendyol sube PostgreSQL kullanici adi operasyonel istisnadir; parolasi degildir)
- `Hosting`, `ReverseProxy`, `Cors`, `AllowedHosts`
- Data Protection ve startup ayarlari
- Ayni bolumde secret iceren AXATA, Trendyol Go, e-Fatura, e-Irsaliye ve SMTP kimlik bilgileri

Bu degerler bootstrap veya gizli bilgi niteligindedir; API arayuzunden okunamaz ve degistirilemez.

## Mikro Ortak Yazim Kuyrugu

`MikroWriteBatching` bolumundeki iki alan, Mikro
`STOK_HAREKETLERI` yazimlarinin farkli IIS instance ve worker'lar arasinda
birbirini kilitlemesini azaltmak icin kullanilir:

| Alan | Varsayilan | Davranis |
|---|---:|---|
| `stockMovementWriteCoordinationEnabled` | `false` | Acikken kapsamdaki Mikro hareket yazimlari SQL Server `sp_getapplock` ile veritabani genelinde tek siraya girer. |
| `stockMovementWriteCoordinationTimeoutSeconds` | `120` | Siradaki yazimin tamamlanmasi icin beklenecek azami sure. Gecerli aralik 5-300 saniyedir. |

Kilit transaction sahibidir. Commit, rollback, baglanti kopmasi veya process
sonlanmasinda SQL Server tarafindan otomatik serbest birakilir. Ayar kapaliyken
kod eski paralel yazim davranisina doner; endpoint ve request/response
sozlesmesi degismez.

Canli acma ve geri donus:

1. `Ayar Islemleri > API Ayarlari > Mikro Yazim Paketleme` bolumunu ac.
2. `Ortak hareket yazim kuyrugu` ayarini etkinlestir ve gerekce girerek kaydet.
3. Degisiklik mevcut instance'ta hemen, diger instance'larda en gec 10 saniye
   icinde uygulanir; IIS restart gerekmez.
4. Bekleme veya beklenmeyen yan etki gorulurse ayni ayari kapat. DB migration,
   trigger degisikligi veya uygulama rollback'i gerekmez.

Kuyruk bekleme suresi asilirsa islem `MIKRO_WRITE_QUEUE_BUSY` ile guvenli
sekilde sonlanir. Transaction henuz hareket yazmadigi icin istemci ayni
`clientRequestId` ve ayni body ile kontrollu tekrar yapabilir.

## Veritabani

`api_runtime_settings` yalniz etkin override degerini tutar. Birincil anahtar `section_name`, optimistic concurrency alani `version`'dir.

`api_runtime_setting_audits` eski/yeni JSON, kullanici, zaman, surum ve degisiklik nedenini saklar. Varsayilana donmek audit kaydini silmez; yalniz override satirini kaldirir.

Migration: `20261201052055_AddApiRuntimeSettings`

## Yetkiler

- `ayar-islemleri.api-ayarlari.manage`
- `ayar-islemleri.api-ayarlari.list`
- `ayar-islemleri.api-ayarlari.detail`
- `ayar-islemleri.api-ayarlari.update`
- `ayar-islemleri.api-ayarlari.critical-settings`

Kritik bolumleri kaydetmek veya varsayilana dondurmek icin hem `update` hem `critical-settings` gerekir. Administrator rolu migration ile tum yeni yetkilere sahip olur.

## Endpointler

- `GET /api/ayar-islemleri/api-ayarlari`
- `GET /api/ayar-islemleri/api-ayarlari/bolumler/{sectionName}`
- `PUT /api/ayar-islemleri/api-ayarlari/bolumler/{sectionName}`
- `POST /api/ayar-islemleri/api-ayarlari/bolumler/{sectionName}/varsayilana-don`
- `GET /api/ayar-islemleri/api-ayarlari/bolumler/{sectionName}/gecmis?take=50`

Guncelleme ve sifirlama istekleri mevcut `expectedVersion` ile gonderilir. Baska bir kullanici once kaydetmisse API `API_RUNTIME_SETTING_CHANGED` kodlu `409` dondurur.

## Ariza Davranisi

- Auth DB baslangicta erisilemiyorsa API dosya ayarlariyla acilir.
- Runtime ayar tablosu henuz yoksa mevcut uygulama davranisi degismez.
- Sonraki DB yenilemesi basarisiz olursa son basarili ayar bellekte korunur.
- DB'deki gecersiz veya beyaz liste disi kayitlar uygulama tarafindan etkinlestirilmez.
