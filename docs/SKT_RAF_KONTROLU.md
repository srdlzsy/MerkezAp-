# SKT Raf Kontrolu

## Amac

Bu modul magazadaki urunlerin rafta gorulen son kullanma tarihlerini ve miktarlarini takip eder. Stok sayimi veya Mikro parti/lot takibi degildir.

## Veri Sahipligi

- Urun kodu, adi, birimi ve barkodu Mikro'dan okunur.
- Raf gozlemleri AuthDB'deki `expiry_shelf_checks` ve `expiry_shelf_batches` tablolarinda saklanir.
- Indirim, iade, raftan kaldirma ve zayiat islemleri `expiry_shelf_actions` tablosunda tarihce olarak tutulur.
- `STOK_HAREKETLERI`, `SAYIM_SONUCLARI`, `PARTILOT` ve mal kabul evraklarina yazilmaz.

## Terminal Akisi

Terminal, `/api/stok-islemleri/skt-raf-kontrolu` adresine `clientRequestId`, `warehouseNo`, `stockCode`, `barcode`, `note` ve `batches` alanlarıyla kayıt gönderir. Kapatma veya iptal için `POST /{checkId}/aksiyonlar` isteğine `batchId`, `type` ve `note` eklenir. Bu işlemde miktar gönderilmez.

1. Kullanici `Stok Islemleri > SKT Raf Kontrolu` ekranini acar.
2. Barkod veya stok kodu okutur.
3. Rafta bulunan SKT tarihini ve miktari girer.
4. Ayni urunde baska tarih varsa `Baska SKT ekle` ile yeni satir acar.
5. Kaydeder; ekran yeniden barkod okutmaya hazir hale gelir.

Her sube + urun + SKT tarihi ayri izlenir. Farkli tarihler ayri zamanlarda da kaydedilebilir;
bir tarihi kaydetmek diger tarihleri listeden kaldirmaz. Ayni tarih yeniden kontrol edilirse
son gozlenen miktar kullanilir, onceki miktara eklenmez. Ornegin 25 Aralik icin 10 adet,
28 Aralik icin 6 adet iki satirdir. 25 Aralik tekrar 4 adet kaydedilirse satirlar 4 ve 6 olur.

Aktif kayitlar uzerinden `Yeniden kontrol et`, `Takibi kapat` ve `Kaydi sil (iptal)`
islemleri yapilabilir. Kapatma ve iptalde en az 5 karakter neden zorunludur.
Terminal liste aramasi sunucuda stok kodu, urun adi veya barkod uzerinden yapilir;
liste yukleme hatasi bos liste gibi gosterilmez.

ADET urunlerde miktar tam sayi olmak zorundadir. Mikro stok karti ondalikli miktara izin veriyorsa kusurat kabul edilir.

## Angular Akisi

Ekran rotası `/stok-islemleri/skt-raf-kontrolu`. Geçmiş için `GET /api/stok-islemleri/skt-raf-kontrolu/gecmis?warehouseNo=101&stockCode=006600&take=50` örneğindeki gibi depo ve stok kodunu gönderin. `requiresIntegerQuantity` doğruysa birim ADET dışında da tam sayı girin.

Angular ekrani son raf gozlemlerini sure durumuna gore listeler. Yetkili kullanici yeni kontrol ve aksiyon kaydi girebilir. `all-warehouses` yetkisi olan kullanici depo filtresiyle tum subeleri gorebilir.

Son gozlem urun bazinda degil, urunun her SKT tarihi icin secilir. Satir uzerinden miktar
yeniden kontrol edilebilir, takip kapatilabilir veya hatali kayit iptal edilebilir.
Gecmis dugmesiyle, aktif satir kalmasa da stok kodu uzerinden onceki gozlemler ve islemler okunabilir.

## Durumlar

- `Expired`: SKT gecmis.
- `Critical`: 0-3 gun kalmis.
- `Approaching`: 4-7 gun kalmis.
- `RecheckDue`: Son raf kontrolu 7 gunden eski.
- `Tracked`: 8-30 gun kalmis.
- `Safe`: 30 gunden fazla kalmis.

Durumlar sorgu aninda Turkiye tarihine gore hesaplanir; worker gerekmez.

## Aksiyonlar

- `CheckedNoIssue`: Kontrol edildi, sorun yok.
- `BroughtForward`: Urun rafta one alindi.
- `Discounted`: Indirim uygulandi.
- `SupplierReturn`: Tedarikci iadesine ayrildi.
- `RemovedFromShelf`: Raftan kaldirildi.
- `Disposed`: Zayiat islemi yapildi.
- `TrackingClosed`: Bu tarihli urun rafta kalmadigi icin takip kapatildi.
- `RecordCancelled`: Hatali girilen gozlem gerekcesiyle iptal edildi (ekrandaki silme).

Ilk alti aksiyon sadece gozlem tarihcesidir; kendi basina miktar dusmez veya satiri kapatmaz.
Son iki aksiyon belirli bir `batchId` icin, miktar gonderilmeden, gerekceyle kaydedilir.
Gozlem fiziksel silinmez; aktif liste ve ozet sayaclarindan cikarilir. Ayni tarihin eski
kaydi tekrar aktif hale gelmez. Daha sonra yeni bir kontrol yapilirsa yeni gozlem aktif olur.
Guncelligini yitirmis satira aksiyon istegi `409 / EXPIRY_SHELF_BATCH_CHANGED` doner;
kullanici listeyi yenilemelidir. Ayni kapatma/iptal isteginin tekrari ikinci aksiyon olusturmaz.

Bu modul gercek stok miktarini veya SKT partilerinden otomatik dusumu yazmaz. Satirdaki miktar son raf gozlemidir.
Angular, listeyi `includeMovementEstimates=true` ile istediginde API her gorunen urun/depo icin tum aktif SKT tarihlerini
toplar. Tarihler ayni kontrolde sayilmissa Mikro'nun kontrol sonrasinda olusturulmus, iptal edilmemis stok girislerini,
cikislarini ve depolar arasi virmanlarini tek sorguda toplar. Stok etkisi olmayan hareket cinsleri (9, 15) harictir;
ileriki tarihli hareketler bugunku tahmine katilmaz. `gozlenen toplam + giris - cikis` yalniz **urun bazinda tahmini
kalan** verir. SKT bazinda satis/cikis dagitimi yapilmaz; hareketin gercek SKT partisi Mikro'da belli degildir.
Raf gozlemi tum magaza stokunu kapsamayabilecegi, gec kaydedilen/geriye tarihli hareketler ve yalniz aksiyon
olarak kaydedilen raftan kaldirmalar bulunabilecegi icin tahmin fiziksel raf sayimi yerine gecmez.
Aktif SKT tarihleri farkli kontrollerde sayilmissa ortak baslangic yoktur: tahmin verilmez, yeniden kontrol istenir.
Hesaplanan bakiye sifirin altindaysa sifir gosterilir ve yeniden kontrol uyarisiyla isaretlenir.
Mikro sorgusu basarisiz olursa SKT listesi gosterilir, hareket tahmini kullanilamaz olarak isaretlenir.
Eski terminal `includeMovementEstimates` gondermedigi icin sorgu calismaz ve terminal yaniti degismez.
Yeni terminal surumu bayragi gonderir ve urun ozetini ilk SKT satirinda gosterir;
API ve Angular once, terminal daha sonra yayinlanabilir. Yeni tablo veya migration gerekmez.
Liste ve ozetler SQL tarafinda filtrelenir; tum tarihce bellege alinmaz.

## Yetkiler

- `stok-islemleri.skt-raf-kontrolu.page`
- `stok-islemleri.skt-raf-kontrolu.list`
- `stok-islemleri.skt-raf-kontrolu.detail`
- `stok-islemleri.skt-raf-kontrolu.create`
- `stok-islemleri.skt-raf-kontrolu.update`
- `stok-islemleri.skt-raf-kontrolu.all-warehouses`

Migration yeni yetkileri yonetici rolune ekler. Magaza rollerine gerekli `page/list/create` yetkileri yetki ekranindan verilmelidir.

Kapatma ve iptal icin mevcut `update`, gecmis icin `detail` yetkisi kullanilir.
Web ve terminal oturumlarinin rol atamalari ayridir; webdeki yetki terminale otomatik tasinmaz.
Menunun gorunmesi icin terminal profilinde `page`, liste icin `list`, giris icin `create` gerekir.
Yetki duzeltmesinden sonra cihazda oturum bilgileri yenilenmelidir. Yeni rol veya otomatik magaza yetkisi eklenmez.

## Canliya Gecis

1. `AddExpiryShelfControl` migration'i AuthDB'ye uygulanir.
2. Magaza rollerine gerekli yetkiler verilir.
3. API ve Angular yayinlanir.
4. SKT ekranini ve yeni satir islemlerini iceren terminal paketi dagitilir;
   kaynak surum etiketi tek basina cihaza hangi APK'nin kuruldugunu kanitlamaz.

Migration uygulanmadan endpointler tablo bulunamadi hatasi verir. API yayinindan once veya ayni bakim penceresinde migration uygulanmalidir.

### Tarih Bazli Takip Duzeltmesi (21.12.2026)

Bu duzeltme icin yeni migration veya tablo gerekmez; onceki `AddExpiryShelfControl` migration'i yeterlidir.
`POST /api/stok-islemleri/skt-raf-kontrolu` sozlesmesi degismez; eski terminal birden fazla
tarihi tek veya ayri kayitlarda gonderebilir. Kapatma/iptal mevcut
`POST /api/stok-islemleri/skt-raf-kontrolu/{id}/aksiyonlar` endpointine yeni aksiyon turleriyle gonderilir.
Liste yanitina `requiresIntegerQuantity` bilgisi eklenir. Yeni istemci kontrolleri icin API once yayinlanmalidir.

Onceden urunun son kontrolu yuzunden gizlenen farkli tarihler son gozlemleriyle yeniden gorunebilir.
Bunlar gercek stok kabul edilmemeli; magazaci rafta kalmayanlari kontrol edip takiplerini kapatmalidir.
Eski gozlemler toplanmaz, gecmis veya Mikro kayitlari degistirilmez.

Yeni aksiyon turleri yazildiktan sonra eski API ikilisine dogrudan donulmemelidir;
geri donus surumu `TrackingClosed` ve `RecordCancelled` turlerini okuyabilmelidir.
Eski APK'larin API ile calismaya devam etmesi, eski API ikilisinin yeni aksiyonlari okuyabilmesi anlamina gelmez.
