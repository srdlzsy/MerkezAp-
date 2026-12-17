# SKT Raf Kontrolu

## Amac

Bu modul magazadaki urunlerin rafta gorulen son kullanma tarihlerini ve miktarlarini takip eder. Stok sayimi veya Mikro parti/lot takibi degildir.

## Veri Sahipligi

- Urun kodu, adi, birimi ve barkodu Mikro'dan okunur.
- Raf gozlemleri AuthDB'deki `expiry_shelf_checks` ve `expiry_shelf_batches` tablolarinda saklanir.
- Indirim, iade, raftan kaldirma ve zayiat islemleri `expiry_shelf_actions` tablosunda tarihce olarak tutulur.
- `STOK_HAREKETLERI`, `SAYIM_SONUCLARI`, `PARTILOT` ve mal kabul evraklarina yazilmaz.

## Terminal Akisi

1. Kullanici `Stok Islemleri > SKT Raf Kontrolu` ekranini acar.
2. Barkod veya stok kodu okutur.
3. Rafta bulunan SKT tarihini ve miktari girer.
4. Ayni urunde baska tarih varsa `Baska SKT ekle` ile yeni satir acar.
5. Kaydeder; ekran yeniden barkod okutmaya hazir hale gelir.

ADET urunlerde miktar tam sayi olmak zorundadir. Mikro stok karti ondalikli miktara izin veriyorsa kusurat kabul edilir.

## Angular Akisi

Angular ekrani son raf gozlemlerini sure durumuna gore listeler. Yetkili kullanici yeni kontrol ve aksiyon kaydi girebilir. `all-warehouses` yetkisi olan kullanici depo filtresiyle tum subeleri gorebilir.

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

## Yetkiler

- `stok-islemleri.skt-raf-kontrolu.page`
- `stok-islemleri.skt-raf-kontrolu.list`
- `stok-islemleri.skt-raf-kontrolu.detail`
- `stok-islemleri.skt-raf-kontrolu.create`
- `stok-islemleri.skt-raf-kontrolu.update`
- `stok-islemleri.skt-raf-kontrolu.all-warehouses`

Migration yeni yetkileri yonetici rolune ekler. Magaza rollerine gerekli `page/list/create` yetkileri yetki ekranindan verilmelidir.

## Canliya Gecis

1. `AddExpiryShelfControl` migration'i AuthDB'ye uygulanir.
2. Magaza rollerine gerekli yetkiler verilir.
3. API ve Angular yayinlanir.
4. Yayinlanmamis Terminal `1.1.116+2116` paketi SKT ekraniyla birlikte dagitilir.

Migration uygulanmadan endpointler tablo bulunamadi hatasi verir. API yayinindan once veya ayni bakim penceresinde migration uygulanmalidir.
