# Mikro Stok Hareketleri Kilit Analizi

Bu belge, 2026-10-19 tarihinde canli `MikroDesktop_FURPA_2024` veritabaninda
gorulen create gecikmelerinin salt-okuma incelemesini ve 2026-12-16 itibariyla
uygulanan yazim koordinasyonunu ozetler.

## Canli Bulgular

- `STOK_HAREKETLERI` yaklasik 218 milyon satirdir.
- `STOK_HAREKETLERI_OZET` yaklasik 22 milyon satirdir.
- Veritabaninda `READ_COMMITTED_SNAPSHOT` kapaliydi.
- Zayiat/masraf liste sorgusu ayni depo ve gun icin iki kez paralel calisiyor,
  uygun filtered index bulunmadigi icin uzun tarama yapiyordu.
- Bu `SELECT` istekleri `STOK_HAREKETLERI` create yazilarini bloke ediyordu.
- Liste istekleri bittikten sonra ikinci darbogaz goruldu: Mikro
  `mye_STOK_HAREKETLERI_Trigger`, cok satirli bulk insertlerde
  `STOK_HAREKETLERI_OZET` sayfalarinda `LCK_M_U` zinciri olusturuyordu.
- Bir root blocker arkasinda firma mal kabul ve diger stok hareketi create
  istekleri dahil cok sayida API transaction'i siraya giriyordu.
- `Guvenli Yazmalar` tablosu bu SQL kilidini olusturmuyordu. Buradaki
  `Processing`, `MIKRO_WRITE_QUEUE_BUSY` ve
  `MIKRO_WRITE_OUTCOME_UNCONFIRMED` kayitlari cogunlukla kilit/gecikmenin
  sonucudur.

## Kod Duzeltmeleri

1. Zayiat/masraf liste sorgusu SQL Server'da `ReadUncommitted` transaction ile
   calisir. Liste okumasi create yazilarinin onune tablo/page read lock koymaz.
2. Sorguya `Furpa:List:StockReceipt` etiketi eklenmistir. Canli SQL ekraninda
   kaynak daha kolay ayirt edilir.
3. `SqlBulkCopy` belge atomikligini korur, fakat `BatchSize=1` kullanir. Mikro
   trigger'i her satirda hizli tek-satir koluna girer; 22 milyon satirli ozet
   tablosunda cok satirli update taramasi olusmaz.
4. Izleme ekraninda trigger kilidi
   `stock-summary-trigger-contention` recommendation koduyla ayri gosterilir.
5. Guvenli yazma stale esigi, gercek create timeout/lease profiliyle uyumlu
   olarak 12 dakikadir.
6. `MikroWriteBatching:StockMovementWriteCoordinationEnabled=true` iken
   kapsamdaki tum API instance ve worker'lari ayni SQL application lock
   kaynagini kullanir: `Furpa:Mikro:STOK_HAREKETLERI:Write`.
7. Kilit Mikro transaction'i baslatildiktan hemen sonra, ilk hareket yazimindan
   once alinir. Bu nedenle sira bekleyen islem tabloya yarim satir yazmaz.
8. Kilit `LockOwner=Transaction` ile alinir. Commit/rollback/baglanti kopmasi
   kilidi otomatik serbest birakir; uygulama tarafinda unutulmus kalici kilit
   olusmaz.

## Ortak Yazim Kuyrugu Kapsami

Ortak koordinasyon su dogrudan Mikro hareket yollarinda uygulanir:

- firma mal kabul, firma sevki ve firma iadesi,
- depolar arasi sevk ve depo iadesi,
- zayiat, masraf fisi ve virman,
- manav mal kabul ve manav operasyon duzeltmeleri,
- depo mal kabul/sevk belge guncellemeleri,
- AXATA G01, outbound delivery ve dinamik sayim importlari,
- Mikro stok hareketi belge duzeltme/silme islemleri.

Bu kilit `clientRequestId` idempotency korumasinin yerine gecmez. Auth DB
rezervasyonu ayni mantiksal istegin tekrarini engeller; SQL application lock ise
farkli ve gecerli evraklarin Mikro trigger'i icinde birbirini kilitlemesini
azaltmak icin fiziksel yazimlari siraya alir.

Kuyruk timeout'u `StockMovementWriteCoordinationTimeoutSeconds` ile 5-300 saniye
arasinda ayarlanir. Timeout halinde `MIKRO_WRITE_QUEUE_BUSY` doner. Islem ilk
hareket yazimindan once durdugu icin sonuc belirsiz degildir ve ayni istek
kimligiyle tekrar denenebilir.

## Depo kabulünde uzun beklemeler

- `MikroWriteBatching:ReceivingFirstWriteTimeoutSeconds` ortak kilit açıkken SQL Server üzerinden depo kabulünde ilk yazma komutunun süresini sınırlar. Varsayılan 8 saniyedir. 3–30 saniye arasında ayarlanabilir. `0` ile yalnız bu özellik kapanır.
- İlk yazmada SQL zaman aşımı (-2 veya 1222) olursa işlem geri alınır. Geri alma başarıyla tamamlanırsa ortak kilit bırakılır. API 500 ms bekler, aynı evrakı tekrar okuyup doğrular ve normal komut süresiyle yeniden dener. Belgeye özel kilit bu sırada korunur.
- Bu süre tüm isteğin bitiş süresi değildir. İptal, doğrulama hatası veya commit aşamasındaki belirsizlik bu özel denemeyi başlatmaz. Fark iadesi kabulden sonra yürür.
- `Mikro.StockMovementWrite` kayıtlarında `BeklemeMs` ortak kilide girişte geçen süreyi, `SüreMs` kilit alındıktan sonra commit veya rollback sonuna kadar geçen süreyi gösterir. Eşikler sırasıyla 1 ve 2 saniyedir. `Session` değerini aynı saatteki Veritabanı İzleme olaylarında arayın. Dış uygulamanın kilidi devam ederse diğer işlemler de bekleyebilir.

## Acma, Izleme ve Geri Donus

- Repodaki guvenli varsayilan `StockMovementWriteCoordinationEnabled=false`tir.
- Canlida ayar `appsettings.Production.json`, ortam degiskeni veya API Runtime
  Ayarlari ekranindaki `MikroWriteBatching` override'i ile acilabilir.
- Runtime ekranindan acma/kapatma IIS restart gerektirmez; diger instance'lar
  en gec 10 saniyede yenilenir.
- Acil geri donus icin yalniz bu bayrak `false` yapilir. Migration, index veya
  Mikro trigger rollback'i yoktur.
- Bayrak kapatildiginda aktif transaction kendi kilidini commit/rollback ile
  bitirir; yeni transaction'lar application lock almadan eski davranisla devam
  eder.

## Gerekli Indexler

Acil iki filtered index:

```text
IX_FR_STH_StokFisi_Liste
IX_FR_STH_StokFisi_Trace
```

Kurulum scripti:

```text
docs/UYGULAMA_INDEXLERI.sql
```

Bu script 218 milyon satirli tabloda yogun saatte calistirilmaz. Dusuk trafik
veya bakim penceresinde, devam eden create istekleri tamamlandiktan sonra
uygulanir. `ONLINE=ON` tabloyu tamamen kapatmaz; yine de baslangic/bitiste schema
lock ve kurulum boyunca ciddi IO/CPU kullanimi olabilir.

## Yayin Sirasi

1. Yeni API surumunu yayinla. Bu adim liste read lock ve bulk-trigger batch
   sorununu kod tarafinda azaltir; ortak kuyruk varsayilan olarak kapali kalir.
2. `/health/ready` ve `Veritabani Izleme > Canli SQL` ile worker/DB durumunu
   kontrol et.
3. Dusuk trafikte acil iki index scriptini Mikro DB'de calistir.
4. Ayni depo/gun zayiat ve masraf listelerini ac; sureyi once/sonra olc.
5. Runtime ayarindan ortak hareket yazim kuyrugunu ac. Es zamanli firma mal
   kabul ve sevk create testinde application lock beklemesini, `LCK_M_U`,
   `LCK_M_IX`, blocked request ve acik transaction sayilarini izle.
6. Bekleme suresi kabul edilemezse bayragi kapat; uygulama veya DB rollback'i
   yapmadan eski paralel davranisa don.
7. `Guvenli Yazmalar` kayitlarini otomatik silme. Ilgili
   `offline-sync/{clientRequestId}` veya inceleme akisi ile uzlastir.

## Basari Kriteri

- Zayiat/masraf liste sorgusu saniyeler yerine kisa surede tamamlanir.
- Liste `SELECT`i create `BULK INSERT` isteklerini bloke etmez.
- `mye_STOK_HAREKETLERI_Trigger` kaynakli uzun `LCK_M_U` zinciri olusmaz.
- Firma mal kabul create istekleri 300 saniyelik kuyruk timeout'una ulasmaz.
- Yeni `MIKRO_WRITE_QUEUE_BUSY` ve belirsiz sonuc kayitlari belirgin bicimde
  azalir.

## Mudahale Kurali

- Bir kilit zincirinde once root blocker'in SQL'i, program adi, baslangic zamani
  ve transaction yasi kontrol edilir.
- Tum bekleyen API SPID'leri topluca `KILL` edilmez. Bu, rollback yukunu artirir
  ve kullanici sonuclarini daha belirsiz yapar.
- `KILL` yalniz etkisi dogrulanmis tek root blocker icin, yetkili kullanicinin
  gerekceli aksiyonuyla son secenek olarak kullanilir.
- Mikro vendor trigger'i canlida dogrudan degistirilmez veya kapatilmaz. Ozet
  stok tutarliligi bu trigger'a baglidir.

## Depolar arası sevk ve depo iadesinde ek satırlar

**Ayar İşlemleri → API Ayarları → Mikro Yazım Paketleme** bölümünde
**Ek stok hareketlerini toplu yaz** seçeneğini ve **Toplu yazma için en az ek satır sayısı**
alanını kullanın. Kaydettiğiniz ayarlar API yeniden başlatılmadan yeni işlemlere uygulanır.

`MikroWriteBatching:MovementExtraBulkEnabled` varsayılan olarak kapalıdır.
Açıldığında ilgili akışın ana hareket toplu yazımı da açık olmalıdır
(`InterWarehouseShipmentEnabled` veya `WarehouseReturnEnabled`).
`MovementExtraBulkThreshold` varsayılan olarak 30 ek satırdır. Daha küçük evraklar
mevcut EF yolunda kalır. Mikro şeması ve GUID üretimi değişmez.

`STOK_HAREKETLERI_EK` satırları aynı işlem içinde en fazla 100 satırlık paketlerle
yazılır. Kısıtlar ve tetikleyiciler çalışır. Etkinleştirmeden önce özel tetikleyicilerin
çok satırlı `inserted` kümesini desteklediğini kontrol edin. Bir hata olursa evrak
işlemi geri alınır. Normal akışa dönmek için seçeneği kapatın.

Toplu yazım etkin olduğunda `Mikro EK toplu yazım` logunda `EkMs` ek satırların
hazırlık ve yazma süresini, `KalanEFMs` sonraki `SaveChangesAsync` süresini verir.
Kalan sürede bağlı sipariş güncellemeleri dahil tüm bekleyen EF işlemleri yer alır.
Commit ve kilit bekleme süreleri ayrıdır.
