# Trendyol Go Market Entegrasyonu

Son kod/dokuman karsilastirmasi: 24.12.2026. Kapsam Uber Eats Trendyol Go **Market/Grocery** API'sidir; Yemek API'si degildir. Bu belge mevcut kodun yaptigini anlatir, canli sistemde basarili islem yapildigina dair kanit yerine gecmez.

## Gonderim Sonucu ve Kullaniciya Hata Gosterimi

Trendyol'un istegi kabul etmesi, urunun guncellendigi veya sube kasasina
yazildigi anlamina gelmez. Uc sonuc ayri izlenir: gonderim, Trendyol batch
satir sonucu ve sube POS transaction sonucu. Basarili POS islemi Trendyol'da
reddedilen diger urunlerin de guncellendigi anlamina gelmez.

Paket detayinda `SUCCESS`/`COMPLETED`, `FAILED` ve henuz kesinlesmeyen
satirlar ayrilir. Islenen veya bilinmeyen durumdaki satirlar `toplam - hatali`
yontemiyle basarili sayilmaz. Hata nedeni adetleri tekillestirilmis mesaj
sayisindan degil, ilgili urun satirlarindan hesaplanir. Bir satirin birden
fazla hata nedeni olabilir; hata gruplarinin toplami satir toplamini asabilir.

| Durum | Anlami | Kullanici islemi |
|---|---|---|
| Gunluk stok kilidi | Panel/picker stok guncellemesi nedeniyle TGO gun sonuna kadar degisikligi reddetmis | Gun sonrasinda yeniden kontrol edin; ayni istegi surekli tekrarlamayin |
| Katalog/barkod eksik | Urun ilgili TGO magazasinda bulunamamis veya eslesmemis | Magaza katalogunu ve barkod eslemesini kontrol edin |
| Stok nedeniyle kapali | TGO stoga bagli satis kapatma kurali uygulamis | Gercek stok ile gonderilen miktari kontrol edin; yapay stok artirmayin |
| Baglanti/erisim sorunu | Trendyol servisine veya sube kasasina ulasilamamis | Kaynak sistem ve baglanti ayrintisini kontrol edin |
| Diger ret | Yukaridaki bilinen kurallara girmeyen hata | Orijinal mesaj ve paket kimligiyle inceleyin |

Marka, kategori, fiyat ve kisa surede tekrarlanan istek kurallari da mevcut
siniflandirmada korunur. Ham Trendyol mesajlari degistirilmez; anlasilir
baslik, etki ve onerilen islem ayri alanlarda sunulur. Bu alanlar yardimci
raporlama bilgisidir; kendi basina yeni otomatik gonderim baslatmaz.

Ayni barkodun katalog acilisi, fiyat/stok aktarimi ve sadece stok aktarimi
ayri islem satirlaridir; toplam islem sayisi benzersiz urun sayisi degildir.
Ilk ret, yalniz ayni magaza/barkod/islem icin daha sonraki basarili sonuc
dogrulanabildiginde duzelmis sayilabilir. Toplam sonraki basari adedini ilk
hata adedinden cikarmak guvenilir bir cozulme kaniti degildir.

Excel ve detay listesi ayni hata basligini/onerilen islemi kullanir. Rapor,
okunabilen paket sonuclarinin anlik gorunumudur; sorgulanamayan paket varsa
eksik kapsam kullaniciya bildirilir. Eski bir Excel dosyasi, o urunlerin hala
hatali oldugunu tek basina kanitlamaz. Yalniz stok paketinde fiyat
gonderilmediginden fiyat alaninin bos olmasi hata degildir.

Bu duzenleme yeni tablo, migration, indeks veya terminal APK gerektirmez.
Trendyol'a 1000'lik gonderim, POS yazma transaction'i ve tekrar deneme
politikasi degismez. Liste gosterimini duzeltmek canli sistemdeki retleri
kendiliginden kaldirmaz.

## Hata ve Eşleştirme Merkezi

1. Gün veya canlı gönderim seçin. Ekranda depo, arama ve durum filtreleriyle kontrol edilecek mağazaları daraltın. Düğmedeki sayı mağaza sayısıdır. Kontrol seçilen mağazaların ilgili gün veya paketlerindeki hata satırlarını kapsar. Aynı anda en çok iki mağaza sorgulanır.
2. Günlük kilitli satırlar için ayrıca katalog okunmaz. En fazla üç farklı barkodda doğrudan barkod aranır. Sonuç eksik veya belirsizse tam mağaza kataloğuna geçilir. Önce barkod, bulunamazsa stok kodu kullanılır. Birden fazla aday veya uyuşmayan stok kodu otomatik gönderime açılmaz.
3. Aynı API örneği, aynı mağaza ve depo için hatadan sonra okumaya başladığı kataloğu en fazla 120 saniye kullanır. `TrendyolGo:PreviewCacheSeconds` değeri 0 ise tekrar kullanım kapanır. Mikro fiyatı, miktarı ve ana birimi her kontrolde yalnız eşleşme adayları için okunur. Katalog veya fiyat gönderimi ilgili kontrol verilerini geçersiz kılar.
4. Durdur, doğrulama isteklerini iptal eder. Sonucu belirsiz veya pakete alınmış satırları İşlem Takibi üzerinden kontrol edin. Tekrar kontrol aynı ekran açıkken bu satırları yeniden gönderime açmaz.
5. Gönderim yalnız hazır ve seçili barkodlar için yapılır. Hata kontrolü, mağazanın genel fiyat önizlemesini değiştirmez. Kontrol anahtarı tek kullanımlıktır ve en fazla 30 dakika geçerlidir. Aynı mağazada yeniden kontrol, API yeniden başlatma veya anahtarın süresinin dolması halinde tekrar kontrol edin. Gönderimden önce Mikro değerleri yeniden okunur. Paket numarası, kasa yazımını doğrulamaz.
6. Arka planda bir paket işlenirken alternatif barkod ve katalog oluşturma adımları aynı stok kodu sorgusunu paylaşır. 51–250 anahtar için ilk sayfadan katalog boyutu okunur. Sayfa sayısı ve eşzamanlı sorgu sınırlarına göre daha az tur isteyen yöntem seçilir. Yeni paket kendi kontrolünü yapar. Eksik ürün yanıtıyla otomatik katalog oluşturulmaz.

## Şube bağlantı kontrolü

**Trendyol Go → Şube Bağlantıları** ekranında kapsamı seçip **Bağlantıları kontrol et** düğmesine basın.
Merkez API sunucusu kayıtlı adreslere erişimi sınar. Fiyat gönderimi ve kasa kuyruğu değişmez.
Ekranı kullanmak için `management-view` ve `all-warehouses` yetkileri birlikte gerekir.

- **Trendyol şubeleri** toplu gönderime uygun şubeleri gösterir. Aynı depo birden fazla mağazayla eşleşiyorsa tek satır gösterilir.
- **Tüm kayıtlı şubeler** Furpa `BranchDetails` kayıtlarını kullanır. Trendyol eşleşmesi aranmaz.
- **Ping** kayıtlı şube IP'sinin ICMP yanıtını ölçer. **POS portu** aktarımda kullanılan adrese TCP bağlantısını kontrol eder. Sırasıyla depoya özel adres, ortak sunucu ve şube kaydı kullanılır. Varsayılan port 5432'dir.
- Ping yanıtı yokken TCP açık olabilir. İki adres farklıysa ortak sunucunun erişilebilir olması şubeye erişildiğini göstermez. Portun açık olması PostgreSQL kullanıcı iznini veya fiyatın yazıldığını doğrulamaz.
- **Sorunluları tekrar kontrol et** yalnızca sorunlu satırları yeniler. Diğer satırlarda ilk kontrol saati korunur. Bu işlem başarısız fiyat gönderimlerini tekrar başlatmaz.

`POST /api/entegrasyon-islemleri/trendyol-go/branch-connection-checks` isteğinin gövdesi
`{"scope":"trendyol"}` veya `{"scope":"all"}` olabilir. İsteğe bağlı `warehouseNos` dizisi seçili kapsamı daraltır.
İstemciden IP veya port alınmaz. Yalnız iç ağ adresleri sınanır. Her deneme en fazla iki saniye sürer.
API örneği başına tek kontrol çalışır. Aynı hedefte aynı test bir kez yapılır ve en fazla 16 deneme eşzamanlı yürütülür.

## Aktarım modunu seçme

**Ayar İşlemleri → API Ayarları → Trendyol Go Çalışma Ayarları → Aktarım modu** alanı
`TrendyolGo:ExecutionMode` değerini belirler. Varsayılan `DurableQueue` modudur.
Aktif modu `GET /api/entegrasyon-islemleri/trendyol-go/status` yanıtındaki `executionMode` gösterir.

| Özellik | Kalıcı kuyruk (DurableQueue) | Doğrudan (Direct) |
| --- | --- | --- |
| Trendyol paketleri | En çok 1.000 ürün | En çok 1.000 ürün |
| Paket sonucu ve kasa | Arka planda doğrulama ve teslim | Aynı istekte doğrulama ve teslim |
| Önizleme | Arka planda yenilenir | İstek sırasında hazırlanır |
| Otomatik eksik katalog ve alternatif barkod | Var | Yok |
| Kesinti sonrası devam ve geçmiş | Var | Yok |
| Trendyol yönetim tabloları | İsteğe bağlı | Kullanılmaz |

### Geçiş ve geri dönüş

1. Tüm API örneklerinde yeni gönderimleri durdurun. Paket ve kasa kuyruklarını kontrol edin. Başarısız kasa işlerini de sonuçlandırın.
2. Dosyadaki mağaza ve depo eşleşmelerini, fiyat listesini, rezervi, katalog kurallarını, kasa bağlantısını ve `BranchPosPriceSync:Enabled` değerini doğrulayın. Doğrudan modda DB'deki mağaza istisnaları ve öğrenilmiş barkodlar kullanılmaz.
3. Modu seçip **tüm API örneklerini yeniden başlatın**. Eski ve yeni modları aynı anda çalıştırmayın. Doğrudan modda dört Trendyol worker'ı başlatılmaz. Durumu kontrol edip önce tek şubede deneyin.
4. Doğrudan mod ilk gönderimden önce mevcut kuyrukları kontrol eder. Bekleyen veya işlenen paket ya da teslim edilmemiş kasa görevi varsa gönderim durur. Kalıcı moda dönüp işleri tamamlayın. Tablo veya görev silmeyin.
5. Geri dönüş için kuyruk tablolarının hazır olduğunu doğrulayın, `DurableQueue` seçip API'leri yeniden başlatın. Doğrudan moddaki eksik teslimleri ayrıca kontrol edin. Bu işler sonradan kuyruğa alınmaz.

Doğrudan modda API şube başına paket sonuçlarını en fazla 45 saniye kontrol eder.
Yalnız doğrulanmış fiyat ve satış kapatma satırları mevcut PostgreSQL işlemiyle kasaya yazılır.
Kasa işlemi için ayrıca 30 saniye ayrılır. Yalnız stok paketleri kasaya fiyat yazmaz.
`directOutcome` içinde onaylanan, reddedilen ve doğrulanamayan sayılar ile kasa sonucu ayrı döner.
Bağlantı kesilirse yeniden göndermeden önce Trendyol paketini ve şube kasasını kontrol edin.
Genel Auth DB, kullanıcı yetkileri, API ayarları, Mikro ve Furpa bağlantıları kullanılmaya devam eder.

### Kalıcı kuyruk ve isteğe bağlı yönetim tabloları

Kalıcı mod iki operasyonel tablo kullanır.

- `trendyol_go_batch_follow_up_tasks`: Trendyol batch sonucunu takip eder.
- `trendyol_go_branch_pos_price_sync_tasks`: Basarisi dogrulanmis urunleri
  kasaya yazar; baglanti kesilirse tekrar denemek icin veriyi saklar.

Kalıcı modda yönetim ayarlarını dosyadan kullanmak
kasaya yazimi veya otomatik katalog/fiyat-stok devamini kapatmaz.
Trendyol'a gonderildi cevabi, kasaya yazildi diye kabul edilmez; urun bazli
Trendyol sonucu ve PostgreSQL transaction basarisi yine kontrol edilir.

`TrendyolGo:ManagementStorageEnabled=true` varsayilandir. `API Ayarlari >
Trendyol Go Calisma Ayarlari > Trendyol yonetim ayarlarini DB'den kullan`
kapatilirsa yalniz su sekiz yonetim/eslestirme tablosuna erisim atlanir:
runtime/store settings, categories, category/brand mappings, product category/
brand overrides ve product barcode mappings (`trendyol_go_*`).

Bu modda magazalar, fiyat listesi, odeme plani, rezerv esigi ve POS ac/kapat
degeri sunucu dosyasindan; katalog eslestirmeleri dosya kurallarindan alinir.
DB'deki ogrenilmis barkodlar ve istisnalar kullanilmaz. Magaza ve gerekli
kurallar `TrendyolGo:Stores` / `Catalog` altinda tanimli olmadan bu modu acmayin.
DB'de kapatilmis bir magaza dosyada aciksa dosya kurali gecerli olur.
Yonetim ayari kaydetme/silme `TRENDYOL_STORAGE_DISABLED` ile engellenir;
kasa gorevini listeleme ve yeniden deneme engellenmez. Durum ve yonetim
yaniti `managementStorageEnabled` dondurur; Angular farki gosterir.

Bu ayar kuyruk kayitlarini silmez. Genel Auth DB, kimlik/yetki,
`api_runtime_settings`, iki aktarim kuyrugu ve Mikro/Furpa kaynaklari gereklidir.
DB hatasi otomatik dosya moduna gecirmez; istek boyunca mod sabittir.
Yeni tablo/migration gerekmez. Mevcut migration'lar yonetim tablolarinin
semasini olusturabilir; istege bagli kullanim semanin silinmesi demek degildir.

## Kuyruk boyutu ve saklama süreleri

API Ayarları → Trendyol Go → `QueueMaintenance` alanında aşağıdaki varsayılanlar kullanılır.
Mevcut veritabanı ayarları dosyadaki değerleri geçersiz kılabilir.

| Kayıt | Ne saklanır | Ne zaman temizlenir |
| --- | --- | --- |
| Bekleyen veya işlenen Trendyol paketi | Ürünler ve takip bilgisi | Sonuçlanmadan silinmez |
| Başarılı Trendyol paketi | İşlem kimliği, sonuç özeti, tarihler | Tamamlandıktan 7 gün sonra |
| Başarısız veya kısmi başarılı Trendyol paketi | Kısmi sonuçta barkodları kesin olarak bilinen retler ayrılır. 24 saat sonra ürün kimlikleri ve hata özeti kalır. Eski kayıtlarda hangi satırların reddedildiği bilinmiyorsa gönderilenlerin kimlikleri saklanır. | Tamamlandıktan 7 gün sonra |
| Teslim edilemeyen, bekleyen veya çalışan POS işi | Yeniden denemek için gereken tüm ürün bilgileri | Yaşına göre silinmez |
| Başarılı veya yeni pakete devredilmiş POS işi | Ürün sayısı, kapalı ürün sayısı ve varsa devralan görev kimliği | Tamamlandıktan 7 gün sonra |

- `HistoryRetentionDays=7` başarılı ve devredilen işleri, `FailureRetentionDays=7` sonuçlanmış Trendyol hatalarını yönetir. Her iki değer 1–365 gün olabilir. Süreler yayından önce tamamlanmış kayıtlara da uygulanır.
- `FailureDetailHours=24` hata ayrıntılarının küçültülme ve geçmiş sayacına taşınma eşiğidir. Geçmişe taşımak, ürünü başarılı saymaz.
- `BatchSize=100` her silme ve küçültme adımının üst sınırıdır. İlk bakım yaklaşık bir dakika sonra başlar. `IntervalMinutes=10` tur aralığını, `TimeBudgetSeconds=20` tur süresini belirler. Süre aşılırsa sonraki tur kalanı işler.
- `Enabled=false` bakım ve küçültmeyi durdurur. Kasa ve Trendyol aktarımı sürer.

[Kuyruk boyutu sorgusu](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/TRENDYOL_GO_KUYRUK_BOYUTU.sql) ile bakım öncesi ve sonrası görev sayılarını ve JSON boyutunu karşılaştırabilirsiniz. Yedi günden eski işler sütunu silme listesi değildir. Başarısız POS işleri de bu sayıya girebilir.

### Aktarım güvenliği

- Normal bekleme kontrollerinde ürün listesi okunmaz. Satırları bekleyen veya barkodları uyuşmayan paket sonuçlanmaz. Yalnız toplamlar varsa tüm satırların sonucu kesinleşmeden kasa aktarımı yapılmaz.
- Fiyat veya satış kapatma paketinin doğrulanmış satırları için POS görevi kaynak paket görevinin kimliğini kullanır. Aynı takip işlemi tekrarlandığında ikinci kasa görevi açılmaz. Yalnız stok güncellemesi kasaya fiyat yazmaz.
- Katalog onayı ve alternatif barkod sonrasında depo eşleşmesi, fiyat, stok, rezerv eşiği ve satış izni yeniden okunur. Satışa kapanan ürünler kapatma isteğine ayrılır. Fiyat ve stok için ana birim kullanılır. Eski kasa kuyruğundaki farklı birimler kontrol için durdurulur.
- Şube kilidi altında yalnız aynı mağaza ve depodaki bekleyen işler karşılaştırılır. Yeni paketin stok kodu ve fiyat listesi bazında eski paketin tüm ürünlerini kapsaması gerekir. Fiyat ve depo tarihleri ayrı kontrol edilir. Eşit tarihte değerler de aynı olmalıdır. Eksik tarih, eksik ürün, farklı birim veya çelişki varsa eski görev korunur.
- `Superseded` yeni pakete devredildi anlamına gelir. Kasaya yazıldığı anlamına gelmez. Başarısız veya çalışan kasa görevleri devredilmez. Durmuş kasa işleri için bağlantıyı düzeltip yeniden deneyin.
- Şube kullanıcısı fatura bağlantısı gönderdiğinde API, paket numarasıyla Trendyol’dan aldığı mağazayı kullanıcının yetkili olduğu mağazalarla karşılaştırır.

Bu alanlar API Ayarlari ekranindan kritik ayar yetkisi, surum ve neden
kaydiyla degistirilir. Canli veri elle silinmez; normal deploy sonrasinda
bakim kucuk paketlerle ilerler. SQL veri dosyasinin disk boyutu aninda
kuculmeyebilir; acilan sayfalar yeniden kullanilir. Otomatik SHRINK yoktur.

## Sube Aktarim Kuyrugu ve Toplu Hedefler (23.12.2026)

- Trendyol'a gönderilen paketlerde üst sınır 1.000 üründür. Şube PostgreSQL
  aktarımı için API Ayarları → Trendyol Go → Kasa yazım paketi alanı kullanılır.
  `TrendyolGo:BranchPosPriceSync:WriteBatchSize` varsayılan 100, izin verilen
  aralık 1–250 üründür. 1 seçilirse her çağrıda tek ürün işlenir.
- Bir görevin tüm paketleri aynı transaction içinde çalışır. Stok ve fiyat
  listesi tekrarlarında son satır kullanılır. Her pakette anahtarlar sıralı
  kilitlenir. Fiyat ve depo değişim tarihleri ayrı kontrol edilir. Hata olursa
  önceki paketler de geri alınır ve kasa senkronizasyon anahtarı değişmez.
- Kasa worker'ı 20 görevlik turu son grupta da iş alarak tamamlarsa 1 saniye
  sonra tekrar kontrol eder. İş bulamadığında veya tur hata verdiğinde
  `WorkerIntervalSeconds` uygulanır. Şube bazlı bekleme ve yeniden deneme
  süreleri aynen geçerlidir.
- Başarı logundaki `ItemCount` görev satırlarını, `WrittenItemCount` eklenen
  veya güncellenen stok ve liste anahtarlarını, `BatchSize` paket sınırını,
  `PosElapsedMs` şubeye bağlanma ve transaction dahil yazma süresini gösterir.
  Güncel ürünler için yazılan sayının sıfır olması mümkündür.
- `TrendyolGo:BranchPosPriceSync:Parallelism=2` farkli subeleri paralel isler.
  `1` eski seri calismaya doner; gecerli aralik 1-4'tur. Her subenin tum isi
  boyunca Auth DB session application lock tutulur; IIS instance'lari dahil
  ayni subede ikinci islem acilmaz. SQL baglantisi kaybedilirse islem token'i
  iptal edilir. Zamanli lease bitmesi tek basina sahipligi kaldirmaz.
- `BranchFailureCooldownSeconds=300` baglanti/yetkilendirme hatasi alan
  subenin diger gorevlerini de bekletir. Gorevler silinmez; yeni gorevler de
  ayni beklemeyi devralir. Diger subeler ilerler. Durdurulmus gorevler manuel
  yeniden deneme olmadan otomatik acilmaz.
  `BranchFailureCooldownEnabled=false` sube geneli beklemeyi kapatir ve
  mevcut gorev bazli tekrar davranisini korur.
- `GET /api/entegrasyon-islemleri/trendyol-go/bulk-dispatch-stores` toplu
  fiyat/stok gonderimine uygun magazalari kullanicinin depo kapsaminda
  dondurur. Okuma icin Trendyol Go sayfa erisimi yeterlidir; `all-warehouses`
  yoksa yalniz kullanicinin kendi subesi gorunur. Fiyat/stok gonderim
  endpointlerinde yonetme ve tum depolara erisim yetkileri korunur. Aktif magaza eslestirmesi ile
  `Furpa.dbo.Sube_Kasa_Tanimlari` tablosunda en az bir kasasi
  `online_satis_yapabilir=1` olan subeler kesisir. Kasa satirlari subeyi
  cogaltmaz; GSM/PIN/PUK alanlari okunmaz. Bu yerel izin, Trendyol'un anlik
  acik/kapali durumu degildir.
- `BulkDispatchOnlineBranchesOnly=true` bu filtreyi acar;
  `BulkDispatchExcludedWarehouseNos=[50]` merkez test magazasini toplu
  hedeflerden cikarir. Tekil manuel/test islemleri ve siparis gorunurlugu
  degismez. Mevcut kuyruktaki gorevler bu filtre yuzunden silinmez.
- Angular Trendyol Go ekranindaki tum depo secicileri (ust magaza secimi,
  coklu hedef secimi ve gelismis urun sorgusu) artik yalniz
  `bulk-dispatch-stores` listesini kullanir; eski `/stores` listesine fallback
  yapilmaz. Bu nedenle bu secicilerde toplu aktarima uygun olmayan depolar
  gorunmez. Magazaci yalniz kendi uygun subesini, `all-warehouses` yetkilisi
  tum uygun subeleri gorur. Liste okumak fiyat/stok yazma yetkisi vermez.
  Yetkisiz veya hatali cevapta UI hata gosterir, daha genis liste acmaz.
  API adresi ortamin mevcut base URL ayarindan gelir; sabit IP yazilmaz.
- Angular tum subeleri tek tek gonderdigi icin toplu isteklere
  `enforceBulkStoreEligibility=true` ekler. API bu secimi yeniden dogrular;
  eski istemcilerin tekil isteklerinde yeni alan zorunlu degildir.
- `workflow-status` ve `batch-workflows` yanitlari tum aktif isleri korur.
  `take` (1-500, varsayilan 100) yalniz gecmis sayfa boyutudur;
  `historySkip` varsayilan 0'dir. Aktif isler gecmis sayfasindan bagimsizdir.
  Angular gecmis icin onceki/sonraki sayfa sunar.
  Yeni toplu gonderimde gecmis ilk sayfaya doner; gonderim bitene kadar
  gecmis sayfalama bekletilir. Gonderime ait gorulmus sonuclar o oturumda
  korunur; gecmis sayfasindan cikan tamamlanmis islem yeniden bekliyor
  sayilmaz. Bu gecici bellek yeni gonderimde sifirlanir; kuyruk silinmez.
- Batch listesi urun payload'ini yuklemez. Sube POS listesinin urun/adet
  ozetleri SQL'de hesaplanir; urun JSON'u polling yanitina veya API
  bellegine aktarilmaz.
- Ekranda `Sira bekliyor`, `Subeye yaziliyor`, `Subeye yazildi` ve
  `Aktarim durduruldu` ayrilir. Trendyol basarisi kasa basarisi sayilmaz.
  `pg_hba.conf` hatasindaki merkez kaynak IP'si hedef sube IP'si diye
  gosterilmez. Yeni hatalar gercek POS hedefiyle saklanir.

Yeni tablo, migration veya indeks gerektirmez. `Ayar Islemleri > API Ayarlari >
Trendyol Go Calisma Ayarlari` bolumunden paralellik, sube bazli IP adresleri,
port, veritabani/kullanici adi, zaman asimlari, deneme siniri, ortak bekleme,
onizleme/batch takip ve toplu hedef davranisi Auth DB override ile degisir.
Her depo IP'si ayri satirda duzenlenir; JSON girisi gerekmez. Degisiklikler
kritik ayar yetkisi, surum kontrolu ve neden/audit kaydi ile korunur.
Bu bolumde PostgreSQL paket boyutu yoktur; Trendyol yazimlari 1000'liktir.

Kalici modda fiyat listesi, odeme plani, rezerv esigi, stok ozet tablosu, kasa aktarimi
ac/kapat, magaza ve marka/kategori eslestirmeleri mevcut `Trendyol Go >
Yonetim` ekraninda DB'den yonetilmeye devam eder; ayni ayarin ikinci kopyasi
olusmaz. API kimlik/anahtar/token bilgileri, PostgreSQL parolasi ve servis
URL/satici kimligi bu genel ekranda veya audit JSON'unda aciga cikmaz;
sunucu secret/config katmaninda kalir.

Aktarım modu dışındaki ayarlar mevcut instance'a hemen, diğer instance'lara normal koşullarda 10 saniye
icinde uygulanir. Baslamis aktarim kendi baslangic ayarlariyla tamamlanir;
yeni tur yeni ayarlari kullanir. `Dosya Ayarina Don` DB override'i kaldirir,
gecmisi silmez. IP eslestirmesini silmek eski dosya kaydini gizlice geri
getirmez; depo IP listesi DB snapshot'i ile tamamen degistirilir. Dosyaya
donulurse dosya eslestirmeleri yeniden etkinlesir. Parola ve magaza
eslestirmeleri yalniz bu operasyonel override yuzunden silinmez.

## Kisa cevap

API, TGO Market ürün, sipariş, fatura ve iade servislerine yetkili erişim sağlar. Fiyat ve stok değişiklikleri bir veya birden fazla mağazaya gönderilebilir. Kalıcı modda eksik ürün için otomatik katalog akışı vardır. İki modda da siparişler Mikro'da otomatik satış veya fatura evrakı oluşturmaz.

## Mimari ve veri akisi

```text
UI (JWT + permission)
  -> TrendyolGoController
  -> TrendyolGoIntegrationService / TrendyolGoPriceStockWorkbench
  -> TrendyolGoApiClient (Basic Auth, x-agentname, x-executor-user)
  -> api.tgoapis.com veya stageapi.tgoapis.com

Fiyat/stok onizlemede ayrica:
  TGO magazasi katalog sayfasi -> barkod
  barkod -> Mikro BARKOD_TANIMLARI / STOKLAR / STOK_DEPO_DETAYLARI
  Mikro satis fiyati + sube stok miktari -> karsilastirma -> secili satirlar
```

TGO'dan okunan siparis ve iade JSON'u buyuk olcude oldugu gibi istemciye doner; siparis Mikro'da satis/fatura evragina cevrilmez. `status` ve `stores` konfigurasyon verisidir; `connection-test` gercek TGO siparis GET istegi yapar. TGO yazma cevaplari cogunlukla asenkron `batchRequestId` icerir. HTTP 200/204, tek tek satirlarin tamamlandigi anlamina gelmez. Resmi gelistirici portali Uber Eats gecisinde siparis modeli degisiklikleri oldugunu duyuruyor; ham JSON dondurmamiz UI'nin bu degisikliklere otomatik uyum sagladigi anlamina gelmez ([TGO gelistirici portali](https://developers.tgoapps.com/)).

## Kurulum ve erisim

- Config bolumu `TrendyolGo`; `Enabled=false` varsayilandir. Production base URL `https://api.tgoapis.com`, stage URL `https://stageapi.tgoapis.com`.
- Satici kimligi `SupplierId` ile belirlenir. Basic Auth icin `AuthorizationToken` veya `ApiKey`/`ApiSecret` sunucu secret/env ayarinda tutulur; UI'ya veya repo'ya yazilmaz. Bu projede `AuthorizationToken` env adi `TrendyolGo__AuthorizationToken`, acma anahtari `TrendyolGo__Enabled`.
- `AgentName` ve `ExecutorUser`, TGO'nun yazma isteklerinde istedigi `x-agentname` ve `x-executor-user` header degerlerine kaynak olur. `ExecutorUser` islem yapanin e-posta bilgisidir; mevcut tasarimda sabit config degeridir, oturumdaki kullanicidan uretilmez.
- `Stores` listesi TGO `storeId` -> Mikro `warehouseNo` baglantisidir. Config ilk kurulum degeridir; yonetim ekraninda kaydedilen aktif/pasif magaza ve magaza bazli rezerv kaydi veritabanindan config'i ezer. Isim benzerliginden depo secilmez.
- UI menu yetkisi `entegrasyon-islemleri.trendyol-go.page`; sekmelerin okuma/yazma yetkileri `orders-view/manage`, `claims-view/manage`, `price-stock-view/manage`, `store-products-view/manage`, `catalog-view/manage`, `workflows-view/manage`, `management-view/manage`, `advanced-view/manage` olarak ayridir. `all-warehouses` bulunmayan kullanici yalniz kendi subesini gorur. Auth DB'de `20261218144504_SplitTrendyolGoAndMikroEditorPermissions` migration'i uygulanmalidir; Magazaci rolune otomatik yetki eklenmez.
- TGO API key/secret/token bu dokumanda yer almaz. Daha once sohbet veya dosyalarda paylasilan token/secret aciga cikmis sayilmali ve TGO tarafinda yenilenmelidir.

## Kapsam matrisi

`Var`: controller route'u ve upstream cagri kodu var, canli dogrulama yok. `Kismi`: fonksiyon var ama TGO sozlesmesinin parcasi eksik. `Yok`: bu API'de route/akis yok.

| TGO Market yetenegi | Bizde | Sinir / not |
|---|---|---|
| Magaza listesi/eslestirme ve baglanti testi | Var | Magazalar local config'den; test siparis GET ile yapilir. |
| Siparis paketlerini listeleme, siparis no ve paket ID ile okuma | Var | Manuel GET; surekli polling/webhook yok. |
| Siparis kabul (picked), provizyon araligi, hazir (invoiced) | Var | Kullanici/istemci dogru sirayi ve guncel packageId'yi yonetir. |
| Tedarik edilememe bildirimi | Kismi | `items/unsupplied` route'u kodda var; upstream path/body resmi dokuman ve stage ile henuz dogrulanmadi. |
| Alternatif urun, manuel sevk/teslim | Var | TGO islem durumu yeniden okunmali. |
| Fatura linki gonderme | Var | Linkin gecerliligi/arsiv suresi istemcinin sorumlulugunda. |
| Marka listeleme | Var | Kategori agaci ayni kapsamda degil. |
| Kategori agaci ve guncel kategori ID alma | Var | Resmi kategori agaci yonetim ekranindan yenilenir; yalniz aktif `leaf` kategoriler eslemede secilebilir. Attribute katalogu ayri kapsamdir. |
| Urun listeleme | Kismi | `categoryIds`, `title`, `orderBy`, `order` filtreleri yok. |
| Urun olusturma/guncelleme, attribute gonderme | Var | Raw JSON; tam urun kurali/semantik dogrulama TGO'da. Otomatik Mikro -> TGO urun master aktarimi yok. |
| Sube bazli fiyat/stok, satis acma/kapama, batch kontrolu | Var | Fiyat/stok ve otomatik katalog batch'leri kalici kuyrukta urun bazinda takip edilir. |
| Mikro'dan barkod yazmadan fiyat/stok gonderme | Var | Secili/tum magazalar, degisen/tarih/tum modlari; katalog eksigi otomatik devam eder. |
| Iade listeleme | Kismi | `claimIds`, `orderNumber`, `acceptedStartDate`, `acceptedEndDate` filtreleri yok. |
| Iade kabul/red ve JSON itiraz | Kismi | Itiraz gorseli/multipart yok. |
| Satici tarafindan claim olusturma | Yok | Resmi `createClaim` servisi API'ye eklenmedi. |
| Siparis webhook alicisi, otomatik siparis senkronu | Yok | Siparisler UI GET ile cekilir, kalici olay/idempotency kaydi yok. |
| Stage test siparisi olusturma | Yok | Resmi stage-only test servisi proxy edilmez. |
| TGO siparisinden Mikro satis/fatura evragi | Yok | Entegrasyon okuma ve TGO'ya aksiyon gonderme seviyesinde. |
| Uber Eats gecisiyle gelen siparis modeli uyumu | Dogrulanmadi | API ham JSON dondurur; UI alanlari ve operasyon akisi guncel Market ornekleriyle stage'de test edilmeli. |

Kaynaklar: [TGO urun filtreleme V2](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/urun-entegrasyonu/hm-urun-filtreleme-v2), [urun aktarimi](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/urun-entegrasyonu/hm-urun-aktarimi), [kategori kontrolu onerisi](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/urun-entegrasyonu/hm-urun-bilgisi-guncelleme), [siparis webhook'u](https://developers.tgoapps.com/en/docs/trendyol-go-grocery/order-integration/webhook-integration), [iade olusturma](https://developers.tgoapps.com/en/docs/trendyol-go-grocery/returned-order-integration/create-claim).

## Bizim API route'lari

Tum route'lar `/api/entegrasyon-islemleri/trendyol-go` kokunun altindadir. Tam query/default ve ornek response icin [UI API Dokumani](UI_API_DOKUMANI.md#trendyol-go-market-entegrasyonu) kullanilmalidir.

| Grup | Okuma | Yazma |
|---|---|---|
| Durum/magaza | `GET /` veya `/status`, `/stores`, `/connection-test?storeId=` | - |
| Siparis | `GET /orders`, `/orders/by-number/{orderNumber}`, `/orders/{orderId}/invoice-amount`, `/packages/by-ids?id=...` | `PUT /packages/{packageId}/picked`, `/invoiced`, `/items/unsupplied`, `/mark-alternative`, `/manual-shipped`, `/manual-delivered` |
| Urun | `GET /brands`, `/products`, `/products/batch-requests/{batchRequestId}` | `POST /products`, `PUT /products`, `POST /products/price-and-inventory`, `PUT /products/sale-on`, `/sale-off`, `POST /products/seller-attributes` |
| Mikro fiyat/stok (Snapshot) | `GET /price-stock/preview?storeId=&view=actionable` | `POST /price-stock/preview/refresh?storeId=`, `POST /price-stock/dispatch` |
| Mikro fiyat/stok (Dogrudan / Hizli) | `GET /price-stock/direct-preview?storeId=&mode=changed` | `POST /price-stock/direct-dispatch` |
| Kalici batch akisi | `GET /batch-workflows?take=100`, `GET /workflow-status?take=100` | - |
| Mikro urun katalogu | `GET /catalog/preview?storeId=&view=actionable` | `POST /catalog/dispatch` |
| Yonetim | `GET /management?categorySearch=` | `PUT /management/settings`, `PUT/DELETE /management/stores`, `POST /management/categories/refresh`, `PUT/DELETE /management/brand-mappings`, `PUT/DELETE /management/category-mappings`, `PUT/DELETE /management/product-overrides` |
| Fatura linki | - | `POST /invoice-links` |
| Iade | `GET /claims`, `/claims/{claimId}/items/objectionable` | `PUT /claims/{claimId}/accept`, `/reject`, `POST /claims/{claimId}/items/objections` |

GET islemleri icin `list` veya `detail`, yazmalar icin `update` permission gerekir. Cogu TGO JSON cevabi API tarafinda domain DTO'ya donusturulmez; UI `orderNumber`, `packageId`, fiyat, promosyon ve agirlikli urun alanlarini resmi Market modeline gore okumalidir. TGO sipariste `orderNumber` kalir fakat paket parcala/iptal sonrasi `id` (packageId) degisebilir; `lines[].product.saleUnitValue`/`saleUnitType` gercek satilan agirlik icin dikkate alinmalidir ([siparis dokumani](https://developers.tgoapps.com/en/docs/trendyol-go-grocery/order-integration/get-orders)).

## Fiyat/stok: barkod elle girilmeden

1. `GET /stores` ile magaza secilir; `storeId` -> `warehouseNo` eslesmesi gorulur.
2. `GET /price-stock/preview?storeId={id}` hazir snapshot'i hemen doner. Ilk snapshot yoksa uzun taramayi request icinde bekletmez; `snapshotStatus=Preparing` doner ve hosted worker yenilemeyi kuyruktan yapar. UI hazirlanma boyunca ayni GET'i kontrollu araliklarla tekrar cagirir. `PreviewWarmupStoreIds` bos oldugunda uygulama acilisinda katalog taramasi yapilmaz; ilk ekran istegi yenilemeyi kuyruga alir.
3. Worker TGO katalogunun tum sayfalarini `PreviewPageParallelism` siniriyla tarar; canli varsayilan `1` istektir. Sayfalar toplandiktan sonra benzersiz barkodlari Mikro'da en fazla 1000 barkodluk toplu sorgularla **tam eslesme** uzerinden bulur; her TGO sayfasi icin ayri Mikro sorgusu calistirmaz. Hazir snapshot varsayilan 21600 saniyelik (6 saat) `PreviewRefreshIntervalSeconds` araliginda yenilenir. Yenileme boyunca eski snapshot ekranda kalir ve durum `Refreshing` olur.
4. Mikro fiyat, Trendyol Go icin ayrilan `TrendyolGo:PriceListNo` listesinden (varsayilan `3`) ve `PaymentPlanNo` degerinden (varsayilan `0`) depo ve barkod birimi esleserek okunur. Liste 1 veya genel satis fiyati fallback olarak kullanilmaz. Stok kaynagi `UseStockSummaryTable=true` iken hizli ve toplu `STOK_HAREKETLERI_OZET`, kapaliyken `dbo.fn_DepodakiMiktar(stockCode,warehouseNo,today)` fonksiyonudur. Negatif stok sifira cekilir, kesirli stok tam sayiya asagi yuvarlanir. `StockReserveQuantity` artik dusulecek miktar degil esiktir: depo stogu esikten buyukse tam miktar, esite veya altina inmisse `0` gonderilir. Magaza bazinda farkli esik gerekiyorsa ilgili `Stores` kaydina `StockReserveQuantity` yazilir; bu deger genel ayari ezer.
5. `Ready` fiyat/stok farki olan ve gonderilebilir satirdir. `Unchanged` fark yoktur. `Skipped` Mikro barkodu/fiyati eksik, stok karti pasif/satisa kapali veya sayfada duplicate barkod gibi bir neden tasir. UI sebebi gostermelidir.
6. Manuel `Yenile` butonu `POST /price-stock/preview/refresh?storeId={id}` cagirir. Cevap `202 Accepted` olur; ayni magazanin isi zaten kuyrukta/calisiyorsa ikinci yenileme acilmaz.
7. Kullanici gonderim modunu secer ve `previewHash` ile `storeId` degerlerini `POST /price-stock/dispatch` endpointine gonderir. `mode=selected` yalniz `barcodes` listesindeki `Ready` satirlari, `mode=changed` tum `Ready` farklari, `mode=all-existing` ise TGO'da mevcut olup Mikro'da gecerli bulunan `Ready + Unchanged` satirlarin tamamini yeniden gonderir. Gonderimde tum katalog tekrar okunmaz, yalniz gonderilecek barkodlar Mikro'dan yeniden dogrulanir. Fiyat/stok veya snapshot hash'i degismisse backend `409` dondurur; UI yeni onizleme ister.

### Sube POS fiyat senkronu

`price-stock/dispatch` isteginin HTTP 200 almasi POS yazimi icin yeterli degildir. `batchRequestId`, `trendyol_go_batch_follow_up_tasks` tablosuna kaydedilir ve hosted worker TGO batch sonucunu kontrol eder. Yalniz TGO'nun urun bazinda basarili saydigi satirlar, kasalarin kullandigi PostgreSQL `public.stoksatisfiyat` tablosu icin kalici POS kuyruguna yazilir. Hatali urunler subeye yazilmaz; kismi sonuc ekranda `Kismi hata` olarak gorulur.

Uygulama batch kontrolu sirasinda kapanirsa `Processing` kaydinin iki dakikalik kirasi dolar ve yeni instance isi devralir. TGO'nun sonuc penceresi dolmadan takip tamamlanamazsa is kalici hata olur. `20261104112210_AddTrendyolGoBatchFollowUpTasks` migration'i hedef Auth/Furpa veritabaninda uygulanmis olmalidir.

POS worker varsayilan olarak depo `BranchDetails.BranchIpAddress` adresini kullanir. Merkez veya farkli PostgreSQL sunucusu kullanan istisna depolar `WarehouseHosts` ile override edilir; tum depolarda ortak bir hedef gerekiyorsa `BranchPosPriceSync:Host` kullanilabilir. Aktarim `sdp_depo_no + sfiyat_stokkod + sfiyat_listesirano + fiyat_tip_kodu` eslesmesiyle upsert uygular.

- `TrendyolGo:BranchPosPriceSync:Enabled` varsayilan olarak `false` gelir.
- Etkinlestirmek icin merkez sunucunun sube PostgreSQL `5432` portuna erisimi ve PostgreSQL `pg_hba.conf` icinde merkez IP'si icin kullanici/DB izni gerekir.
- Sube kapaliysa is kaybolmaz; kuyruk kaydi `RetryDelaySeconds` sonunda yeniden denenir. `MaxAttempts` varsayilan `5` degeridir. Limit dolunca gorev `Failed` olur, otomatik deneme durur ve manuel kontrol uyarisi gorunur. Ana Trendyol gonderimi uzak sube agini beklemez. Ekranda bu durum `TGO basarili, sube POS aktarimi tamamlanamadi` uyarisi; depo/magaza, urun sayisi, deneme sayisi, son hata ve sonraki deneme zamaniyla gorulur.
- `Password` ayari kod deposunda tutulmamalidir; canli ortamda `TrendyolGo__BranchPosPriceSync__Password` ortam degiskeni kullanilmalidir.
- Kuyruk ayni depo/stok/fiyat-listesi/birim anahtarini transaction advisory lock ile serilestirir. Yazma once tarih kontrollu `UPDATE`, kayit yoksa `INSERT` uygular; uzak POS veritabaninda benzersiz indeks bulunmasina bagimli degildir. Fiyat ve depo blok tarihleri birbirinden bagimsiz karsilastirilir.
- Basarili kalemler `public.stoksatisfiyat` tablosuna yazildiktan sonra ayni PostgreSQL transaction'i icinde `public.sync` tablosundaki `online_satis_fiyatlari_sync` anahtari ilerletilir. Kasa yeni anahtari ancak fiyat ve satis-durdurma satirlari eksiksiz kaydedildiginde gorur.
- TGO satis kapatma batch'inde basarili olan kalemler de ayni kuyruga girer; `SalesBlocked=1`, subede `public.stoksatisfiyat.sdp_satisdursun=1` olarak yazilir. Yonetim tablosu her kuyruk kaydindaki toplam urun ve satisa kapali urun sayisini ayri gosterir.
8. Kabul edilen istegin `batchRequestId` degeri kalici takip tablosuna yazilir. Worker `GET /products/batch-requests/{id}` sonucunu periyodik kontrol eder. Toplu modlarda backend Trendyol limitine uygun en fazla 1000 satirlik paketlemeyi kendisi yapar; UI katalog sayfalama veya paket yonetimi yapmaz.

### Dogrudan degisiklik gonderimi

`direct-preview` Mikro'daki uygun fiyat/depo satirlarini `changed`, tarih veya `all` modunda listeler.

**İsteğe bağlı başlangıç saati**

`mode=changed` için önizleme ve gönderim aynı `sinceDate` değerini kullanır. Mikro yerel saatini, saat dilimi eki olmadan gönderin.

| `sinceDate` | Fiyat kaydının güncelleme aralığı |
| --- | --- |
| Boş | SQL Server'da bugün |
| `2026-12-30` | 30 Aralık gününün tamamı |
| `2026-12-30T14:30:00` | 30 Aralık 14.30 dahil, 31 Aralık 00.00 hariç |

Saat seçildiğinde Angular `syncWebProductPrices` seçeneğini kapatır. Saati temizlemek bu seçeneği yeniden kullanılabilir hale getirir. API de gün başlangıcından sonraki bir saatle yapılan istekte bu seçeneğin fiyat aralığını genişletmesini önler. `mode=all` tarih ve saati kullanmaz. Ayrı stok güncellemesi açıksa diğer aktif web ürünlerinin stokları da gönderilir.

Stok karti/depo detayi tarihleri ve eski `sfiyat_degisti` bayragi fiyat onizlemesine urun eklemez. `onlyFlaggedChanged=true` ayrica ayni gunun bayrakli fiyatlarini daraltir, tarih sinirini asmaz. Bu, fiyat kaydinin guncellenmesidir; tutarin gercekten degistigini tek basina kanitlamaz.

Depo, fiyat listesi, odeme plani ve barkod birimi ayni olan fiyat kayitlarindan son guncellenen tek satir secilir; esit tarihte `sfiyat_Guid DESC` kararlilik saglar. Gun filtresi bu secimden sonra uygulanir, eski fiyat satirina geri dusulmez. Ayni secim `all`, dogrudan gonderim ve yalniz stok senkronunda da kullanilir. Son kaydin iptal/sifir fiyat olmasi satis kapatma davranisini korur; eski pozitif fiyata geri donulmez.

`direct-dispatch`, fiyat onizlemesinden bagimsiz olarak secilen zaman araliginda satisi kapatilan urunleri de `sale-off` icin degerlendirir; fiyat tarihi eski veya degisim bayragi kapali olsa da kapatma kacmaz. Arama ve secili barkod kapsami bu satirlara da uygulanir. Bu nedenle toplu gonderimin toplam kalemi fiyat onizlemesinden fazla olabilir. `syncWebProductStocks` ile tum aktif web urunlerinin stok senkronu ayri olarak devam eder. Kullanici secimini `direct-dispatch` ile gonderdiginde her magaza icin su akis uygulanir:

Angular hedef kapsaminda tek magaza, belirli magazalar veya tum magazalar secilebilir. Belirli magazalar secildiginde her subenin degisen urun listesi kendi Mikro depo numarasi ve stok rezerviyle ayri hesaplanir; ortak bir liste tum subelere kopyalanmaz. Coklu secim listesindeki goz dugmesi secilen subenin detay onizlemesini urun tablosunda acar. Gonderim sonucu da her magazanin gercek kalem ve batch sayisini ayri satirda gosterir. Kullaniciya ait urun limiti yoktur; `take=0` tam liste anlamina gelir. Angular tam listeyi bellekte tutar, ekrani 100 satirlik sayfalar halinde cizer ve `Tumunu Sec` gercek tam listeyi secer.

Coklu sube gonderiminde Angular ayni anda en fazla uc subeyi isler. Her sube ayri HTTP istegi ve ayri API scope'u kullandigi icin bir subenin hatasi digerlerini durdurmaz. TGO sonuc takip worker'i de izole scope'larda varsayilan dort paralel is calistirir; `BatchFollowUpParallelism`, `BatchFollowUpCycleSize` ve `BatchFollowUpWorkerIntervalSeconds` ayarlariyla kontrol edilir.

Onizleme ham depo stokunu, magaza rezerv esigini ve TGO'ya gidecek stogu ayri alanlarda gosterir. Ornegin depo stoku `10`, rezerv esigi `2` ise TGO miktari `10`; depo stoku `2` veya daha azsa TGO miktari `0` olur. Ayni hesap snapshot, dogrudan gonderim, yalniz stok senkronu ve katalog eksigi tamamlandiktan sonraki otomatik ilk fiyat/stok gonderiminde kullanilir.

1. Mikro'da aktif olan barkodlar en fazla 1000 satirlik fiyat/stok batch'lerine gonderilir. Satisi durdurulan, pasife alinan, web gonderimi kapatilan veya fiyati iptal edilen barkodlar `SELLER_CLOSED` sebebiyle magazaya ozel `sale-off` batch'ine ayrilir.
2. Fiyat, stok ve satis kapatma batch'leri kalici takibe alinir. Worker TGO sonucunu urun bazinda kontrol eder; yalniz basarili barkodlari sube POS kuyruguna yazar.
3. TGO'nun katalogda bulunamadigi icin reddettigi barkodlarda once ayni stok kodu ve birime ait TGO barkodu hedefli sorguyla aranir. Tek ve guvenli eslesme bulunursa magaza bazli olarak Auth DB'ye kaydedilir; sonraki gonderimler dogrudan bu barkodu kullanir.
4. Alternatif barkod bulunamayan urunlerde tam katalog yalniz gerekliyse yenilenir. En fazla 50 urunluk kurtarmada tum katalog yerine hedefli TGO urun sorgulari kullanilir.
5. Eksik barkodlar Mikro marka, kategori, KDV ve barkod kurallarini geciyorsa katalog create batch'ine gonderilir. DB'deki Mikro marka ve kategori eslemeleri config varsayilanlarini ezer.
6. Katalog batch'i kabul edilince worker ayni urunlerin ilk fiyat/stok veya yalniz stok batch'ini otomatik acar. Kurtarma batch'inde barkod/katalog kurtarmasi tekrar acilmaz; hatali kayit sonsuz kuyruk olusturmaz.
7. Diger fiyat/stok dogrulama hatalari katalog hatasi sayilmaz. Takip ekraninda her sorun icin sebep, etki, yapilacak islem ve etkilenen urun sayisi ayri gosterilir.

`syncWebProductStocks=true` gonderildiginde secilen fiyat/stok kalemlerine ek olarak Mikro'da web gonderimine acik diger urunlerin stoklari yalniz `barcode + quantity + storeId` ile senkronlanir. Bu satirlar `StockOnly` takip turunde izlenir, fiyat degistirmez ve sube POS fiyat kuyruguna yazilmaz. Fiyat/stok grubunda zaten bulunan barkodlar ikinci kez stok paketine alinmaz. TGO'nun ayni govdeyi 15 dakika icinde tekrar kabul etmedigi paketler basarili sayilmaz; sonuc uyarili olarak kullaniciya doner.

#### Web ürünlerinde fiyat ve stok seçimi

| Seçim | Gönderilecek ürünler | Kasa |
| --- | --- | --- |
| İki kutu da kapalı | Mevcut fiyat filtresine uyan ürünler | Onaylanan fiyatlar |
| Yalnız **Webe Açık Stokları da Güncelle** | Fiyat filtresine ek olarak diğer aktif web ürünlerinin stokları | Ek stok paketleri kasaya yazılmaz |
| **Tüm Web Ürünlerinin Fiyatını da Güncelle** | Fiyatı değişmeyen aktif web ürünleri de fiyat ve stok paketine girer | Onaylanan fiyatlar |

Kasa aktarımı yönetim ayarına bağlıdır. Tam güncelleme varsayılan olarak kapalıdır. Seçilen şube, arama ve barkod kapsamı tam fiyat güncellemesinde korunur. Şube fiyat listesi, ödeme planı, barkod birimi ve rezerv hesabı değişmez. Satışa kapalı ürünler fiyat paketine alınmaz. Mevcut kapatma kuralları çalışır.

Önizlemede ve gönderimde aynı kapsam için `syncWebProductPrices=true` kullanılır. Bu seçenek açıkken `syncWebProductStocks` ayrıca stok paketi oluşturmaz. Fiyat günü filtresinde mevcut koşul, satışa açık ve geçerli fiyatı olan web ürünlerini de kapsar. Bu işlem şube başına aynı Mikro sorgusuyla yapılır. Fiyat ve stok aynı satırda, en fazla 1.000 satırlık paketlerle gönderilir.

#### Canlı takip ve işlem geçmişi

- **Trendyol** etiketinde mağaza kataloğu, stok kilidi veya ret nedenini kontrol edin. **Furpa** etiketinde ürün, marka ve kategori eşlemelerini inceleyin. Bir satırın birden fazla nedeni olabilir. Hatalı satır sayısı nedenlerin toplamından hesaplanmaz.
- **Şube kasası** ayrı bir aşamadır. Otomatik deneme sürerken paketi tekrar göndermeyin. Görev durduysa sorunu giderip yetkiniz varsa sadece kasa görevini yeniden deneyin.
- **Bağlantı** veya **Kontrol gerekli** görünüyorsa önce sonucu yenileyin. İşlem numarasıyla detayına bakın. Kayıt görünmemesi, işlemin gerçekleşmediğini kanıtlamaz.
- Canlı ekranda kaynak sayıları o sorundan etkilenen şubeleri gösterir. İşlem takibinde tüm açık görevler ve gösterilen geçmiş sayfası filtrelenir. Detayda teknik bilgiler açılabilir. Yeni paketlerde tek hatalı satırın barkodu belirlenebilirse özete eklenir. Geçmişte saklanmamış bilgi için paket detayını kullanın.

Katalog kurallarini gecemeyen urunler sessizce atlanmaz; ilgili batch akisi hata veya kismi hata olarak gorunur. Uygun diger urunler islenmeye devam eder.

```json
{
  "storeId": 402535,


  "previewHash": "onizlemeden-gelen-deger",
  "mode": "all-existing",
  "barcodes": []
}
```

Gonderim modlari:

```text
selected      Yalniz barcodes listesindeki Ready farklari gonderir.
changed       Snapshot'taki tum Ready fiyat/stok farklarini gonderir.
all-existing  TGO'da mevcut, Mikro'da gecerli Ready ve Unchanged urunlerin tamamini yeniden gonderir.
```

`all-existing`, `Skipped` urunleri gondermez. Barkod eslesmesi olmayan, Mikro'da pasif/satisa kapali, fiyati sifir veya stoku okunamayan urunler sorun listesinde kalir. Bu mod TGO'da olmayan Mikro urunlerini olusturmaz.

Dogrudan akis TGO'da olmayan uygun Mikro urununu otomatik olusturur. Snapshot tabanli eski akis yalniz TGO'da mevcut urunleri gonderir; manuel katalog ekrani da ayrica kullanilabilir. `POST /products/price-and-inventory` ham endpointiyle 1-1000 satir gonderilebilir, fakat barkod ve fiyat/stok JSON'unu istemci hazirlar. Ilk aktarimda fiyat ve stok birlikte gonderilmelidir. `storeId` atlanirsa TGO islemi tum subelere uygulayabilir; UI bunu rutin sube akisinda hic kullanmamalidir. TGO ayni body'nin 15 dakika icinde tekrarini reddedebilir; timeout sonrasi batch sonucu ve guncel urun durumu kontrol edilmeden yeni istek acilmamalidir ([resmi fiyat/stok kurallari](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/urun-entegrasyonu/hm-sube-bazli-urun-fiyat-stok-guncelleme)).

### Mikro katalog aktarimi

`GET /api/entegrasyon-islemleri/trendyol-go/catalog/preview?storeId=402535&view=actionable&take=0`

Bu endpoint Mikro stok kartlarini ana/master barkodlariyla tarar ve secili magazanin hazir TGO snapshot'i ile karsilastirir. `take=0` filtreye uyan tum satirlari dondurur; pozitif deger yalniz teknik/harici istemcilerin istege bagli daraltmasi icindir. Urun olusturma supplier genelinde calisir; `storeId`, karsilastirma yapilacak TGO katalogu ve sonraki ilk fiyat/stok aktariminda kullanilacak depo baglami icindir.

Durumlar:

```text
Existing         Barkod TGO katalogunda zaten var; create gonderilmez.
Ready            Yeni urun icin barkod, KDV, marka ve kategori hazir.
MappingRequired  Mikro marka veya kategori kodunun TGO ID eslemesi eksik/celiskili.
Skipped          Urun pasif/satisa kapali, barkodsuz, gecersiz barkodlu, fiyatsiz, desteklenmeyen KDV oranli veya duplicate barkodlu.
```

Kategori secim sirasi guvenli ve aciktir:

1. Stok koduna tanimli urun istisnasi.
2. Mikro kategori + ana grup birlikte tanimli kural.
3. Yalniz Mikro kategori kuralı.
4. Config'deki eski acik esleme veya mevcut TGO katalogundan **tek ve celiskisiz** cikarilabilen esleme.
5. Hicbiri yoksa `MappingRequired`; urun gonderilmez.

Cogunluk tahmini otomatik onay sayilmaz. Ayni Mikro kodu birden fazla TGO kategorisine gidiyorsa yanlis eski urunler yeni urunlere yayilmasin diye kullanici onayi beklenir. `DefaultCategoryId` ve `DefaultBrandId` production'da `0` tutulur; eslesmeyen urun `Su (1420)` veya rastgele bir kategoriyle acilmaz.

Katalog onizlemesi ve otomatik eksik urun olusturma, magazanin tam TGO katalog snapshot'i hazir olmadan calismaz. Mevcut barkodlar yeniden `create` edilmez. `DefaultBrandId` ve `DefaultCategoryId` varsayilan olarak `0` yani kapali gelir; dogrulanmis ortak bir ID yoksa acik esleme yapilmali, rastgele `1` kullanilmamalidir. Desteklenmeyen KDV orani da otomatik olarak baska bir orana cevrilmez.

### Yonetim ekrani

Angular Trendyol Go sayfasindaki `Yonetim` sekmesi su canli ayarlari Auth DB'de saklar:

- fiyat listesi no, odeme plani no ve genel stok rezervi,
- TGO magaza ID - Mikro depo no eslesmesi, aktiflik ve magaza bazli stok rezervi,
- sube POS fiyat senkronunu acma/kapama,
- TGO resmi kategori agaci,
- Mikro marka kodu -> TGO marka kurallari,
- Mikro kategori/ana grup -> TGO leaf kategori kurallari,
- stok koduna ozel kategori istisnalari,
- magaza + stok kodu + birim bazinda otomatik ogrenilen alternatif barkodlar,
- son sube POS senkron kuyruklarinin durum ve hatalari.

API token, sifre, supplier kimligi, base URL ve PostgreSQL parolasi panelden degistirilmez; bunlar deployment secret/config olarak kalir. Yonetim ve ogrenilen barkod tablolarina ait guncel migration'lar hedef Auth DB'ye uygulanmadan bu ozellikler kullanilamaz.

```json
{
  "TrendyolGo": {
    "Catalog": {
      "BrandMappings": {
        "ULKER": 10050
      },
      "CategoryMappings": {
        "BISKUVI": 2045
      }
    }
  }
}
```

Toplu gonderim:

```http
POST /api/entegrasyon-islemleri/trendyol-go/catalog/dispatch
```

```json
{
  "storeId": 402535,
  "previewHash": "KATALOG-ONIZLEMESINDEN-GELEN-HASH",
  "sendAll": true,
  "barcodes": []
}
```

`sendAll=true` yalniz `Ready` urunleri en fazla 1000 satirlik TGO create batch'lerine ayirir. Secili gonderimde `sendAll=false` ve onizlemeden gelen barkodlar kullanilir. Hash degismisse istek reddedilir. Response'taki tum `batchRequestId` degerleri kontrol edilmeden fiyat/stok gonderilmez. Urunler TGO tarafinda kabul edilip katalog snapshot'inda `Existing` gorundukten sonra ilgili subede `price-stock/dispatch` ve `mode=all-existing` ile ilk fiyat/stok yuklemesi yapilir.

Katalog create akisi yalniz TGO'nun destekledigi `0`, `1`, `10` ve `20` KDV oranlarini kabul eder. Bosluk veya TGO'nun urun barkodunda kabul etmedigi `?/&%+^'*_` karakterlerini iceren barkodlar gonderilmez; onizlemede gerekcesiyle `Skipped` kalir.

## Diger operasyonlar

**Urun katalogu:** `GET /brands` marka ID'si verir; kategori agaci yoktur. Urun olusturma icin TGO'nun `barcode`, `title`, `brandId`, `categoryId`, `vatRate` gibi zorunlu alanlari saglanir. Urun guncelleme TGO'daki panel bilgisini gunceller; musteriye gorunen icerik icin ek TGO onay/talep sureci gerekebilir. Fiyat/stok ayri endpoint ile guncellenir ([urun olusturma](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/urun-entegrasyonu/hm-urun-aktarimi), [urun guncelleme](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/urun-entegrasyonu/hm-urun-bilgisi-guncelleme)). Satis kapatma isteginde `items[].saleOffReason` gerekir; `UNSUPPLIED`, `SEASONAL_PRODUCT`, `SELLER_CLOSED`, `ARCHIVED` degerleri resmi dokumandadir ([satis ac/kapat](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/urun-entegrasyonu/hm-urun-satisa-acma-kapama)).

**Siparis:** `GET /orders?storeId=...` ile yeni paketler alinir. Sirayla `picked`, gerekiyorsa tedarik edilememe/alternatif, `invoice-amount`, `invoiced` uygulanir. `invoiced` body'de `invoiceAmount`, `bagCount` (en fazla 10), `receiptLink`, `invoiceTaxAmount` vardir. TGO kendi kuryesi/oz kurye ve provizyon tipine gore tutar kurallari uygular; UI tutari otomatik tahmin etmemelidir ([paket statuleri](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/siparis-entegrasyonu/hm-paket-statu-bildirimi)). Alternatif icin `alternativeItems`, `collectedItemIdList`, `alternativeItemIdList` resmi semasiyla gonderilir ve yeni packageId yeniden okunur ([alternatif urun](https://developers.tgoapps.com/en/docs/trendyol-go-grocery/order-integration/alternative-product-shipment)). `items/unsupplied` upstream endpointi teyitsiz oldugu icin stage testi olmadan kullanilmamalidir.

**Fatura ve iade:** `/invoice-links` JSON'u `invoiceLink` ve sayisal `shipmentPackageId` alir. TGO, fatura URL'sinin uzun sure erisilebilir olmasini ister ([fatura linki](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/siparis-entegrasyonu/hm-fatura-gonderimi)). `GET /claims` ve claim accept/reject JSON aksiyonlari vardir; saticinin yeni claim olusturmasi yoktur. Itiraz JSON'u gonderilir, resmi gorselli multipart secenegi yoktur ([iade listeleme](https://developers.tgoapps.com/en/docs/trendyol-go-grocery/returned-order-integration/get-returned-orders), [kabul/red](https://developers.tgoapps.com/en/docs/trendyol-go-grocery/returned-order-integration/claim-accept-reject), [itiraz](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/iade-entegrasyonu/hm-iadeye-itiraz-etme)).

## Hata, tekrar deneme ve canliya alma

- UI `401/403` yetki/kimlik, `400` eksik veya hatali body, `409` onizleme degisti, `429/5xx/timeout` gecici veya belirsiz sonuc olarak ayirmalidir. TGO yazma istegi timeout gorduyse islemin uygulanip uygulanmadigi bilinmez; kontrolsuz ayni veya farkli body ile tekrarlamak risklidir.
- Batch response'taki `batchRequestId`, durum, `failedItemCount`, urun durumlari ve hata nedenleri worker tarafindan kalici olarak takip edilir. TGO batch sorgusu sinirli sure acik olabilir; resmi dokuman 4 saatlik pencere belirtir ([batch kontrolu](https://developers.tgoapps.com/docs/trendyol-go-hizli-market-entegrasyonu/urun-entegrasyonu/hm-toplu-islem-kontrolu)).
- Webhook kullanilacaksa ayri HTTPS Basic Auth alicisi, `id + packageStatus` uzerinden idempotency ve kalici isleme gerekir. TGO webhook'u Created/Cancelled/Delivered/UnSupplied olaylari icin sunar; mevcut API **hicbirini almaz** ([resmi webhook](https://developers.tgoapps.com/en/docs/trendyol-go-grocery/order-integration/webhook-integration)).
- Canliya almadan once: Auth migration ve yetkiler; secret rotasyonu; 60 magaza/depo eslesmesi; stage'de urun GET, fiyat/stok batch ve paket aksiyonlari; `items/unsupplied` resmi yol teyidi; TGO dokumaniyla body alani kontrolu; kullanici onayli UI; batch ve timeout proseduru tamamlanmalidir.
- Mevcut testler servis icin birim testidir. Stage veya production'a gercek istek, fiyat/stok yazma ve siparis/islem sonucunun uctan uca teyidi bu belge hazirlanirken yapilmadi.
