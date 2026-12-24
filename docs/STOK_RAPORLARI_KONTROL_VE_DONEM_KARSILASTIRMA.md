# Stok Raporlari ve Donem Karsilastirma

## Kaynak

Temel raporlar eski Asistan (Depo Stok Listeleme) projesinden uyarlanmistir.
Bugun Angular, API'yi cagirir; API sorgulari yapilandirilmis Mikro veritabaninda
calistirir. Asistan uygulamasinin acik olmasi gerekmez. Bu raporlar salt okunurdur.

## Depo Kapsami

- Normal kullanici kendi deposunu gorur; baska depo istemesi reddedilir.
- `rapor-islemleri.stok-raporlari.all-warehouses` yetkisi olan kullanici
  belirli bir depoyu veya tum depolari sorgulayabilir.
- Fire/Zayiat ve Anlik Fiyat/Stok ekranlarinda da ayni kapsam uygulanir.
- Fire raporundaki fire, ciro ve MNVSF kaynaklarinin her biri depo bazinda
  filtrelenir; iptal edilmis hareketler hesaba katilmaz.

## Kategori Analizi

- Kategori kodu alt kategorileri de kapsar; ornegin `01.02`, `01.02.08.01`
  kodlu urunleri kapsar. Kodun icindeki SQL joker karakterleri literal sayilir.
- Genel arama stok kodu, urun adi veya aktif barkodda aranir. Model filtresi
  stok kartinin model koduna uygulanir. Bu alanlar API'ye de gonderilir.
- Perakende cikislari ve musteri iade girisleri birlikte hesaplanir.
- Iade miktari ve tutari eksiltilir. Giris yonlu iade, giris deposuna aittir.
- Ciro KDV dahil, alti iskonto dusulmus tutardir. Bitis gunu dahildir.

## Donem Karsilastirma

Angular'daki eski Yil Karsilastirma sekmesi Donem Karsilastirma olarak genisletildi.
Mevcut endpoint korunur: `GET /api/rapor-islemleri/stok-raporlari/satislar/yil-karsilastirma`.

1. Birinci donemin baslangic ve bitisini sec.
2. Varsayilan olarak gecen yilin ayni tarihleriyle karsilastirilir.
3. Farkli Tarih Araligi secilirse ikinci donemin iki tarihini de gir.
4. Kirilim sec: Urun, Kategori, Alt Kategori, Segment veya Alt Segment.
5. Istenirse kategori, model, genel arama veya mevcut diger filtrelerle daralt.

Kirilimlar standart `01.02.08.01` kategori kodunun 2, 5, 8 ve 11 karakterlik
seviyeleridir. Adlar `STOK_KATEGORILERI` kaynagindan gelir; ad yoksa kod gosterilir.
Iki donem cakissa bile her donem kendi basina hesaplanir. Iadeler miktardan ve
tutardan dusulur. Karsilastirma tutari eski rapordaki `sth_tutar` bazini korur;
Kategori Analizi'nin KDV dahil net ciro alanindan farklidir.

Yeni opsiyonel query alanlari: `previousStartDate`, `previousEndDate`, `groupBy`,
`search`, `modelCode`. Ikinci donem tarihleri birlikte verilir.
`groupBy`: `stock` (varsayilan), `category`, `subcategory`, `segment`, `subsegment`.
Eski istemciler bu alanlari gondermeden gecen yil karsilastirmasini kullanabilir.
Response alanlari korunur: `currentQuantity`, `previousQuantity`, `currentAmount`,
`previousAmount`, farklar ve yuzdeler. Yuzde alanlari 0-100 olcegindedir;
ornegin `25`, `%25` olarak gosterilir.

## Fiyat Raporlari

- Sube Fiyat Farki: stok/depo/liste/birim/odeme plani/doviz anahtarinda son
  guncellenen fiyat tek secilir. Esit tarihte GUID sirasi kullanilir.
- Iptal edilmis son kayit eski aktif fiyatla degistirilmez. Subenin fiyati,
  ayni kapsamdaki genel depo `0` fiyatina karsilastirilir.
- Liste, birim, odeme plani ve doviz bilgileri response'ta ve Angular fiyat
  gruplarinda ayri tutulur; farkli kapsamlar ayni fiyatmis gibi birlestirilmez.
- Anlik Fiyat/Stok: liste 1, birim 1, odeme plani 0, doviz 0 icin once
  subenin fiyati secilir. Sube kaydi yoksa genel depo `0` fiyatina donulur.
- Anlik sorgu hem stok kodu hem aktif barkod kabul eder. Angular, API'nin
  `branchName`, `currentQuantity`, `latestPurchasePrice` ve `productName`
  alanlarini kullanir; donmeyen KDV/son hareket alanlarini gostermeye calismaz.

## Yayin ve Kontrol

Yeni tablo, migration veya indeks gerekmez. API ve Angular birlikte yayinlanir;
terminal uygulamasinda davranis degisikligi yoktur. Sozlesme dokumanlarinin
Angular ve terminal kopyalari guncellenir.

Rapor kartlarindaki toplamlar donen satirlarin toplamidir. `take` limiti tam
sonucu kesiyorsa kartlar tum sirket toplami olarak yorumlanmamalidir.
SQL Server testleri depo kapsami, iade girisi, tarih araligi, cakisan donemler,
kategori/segment kirilimi, cift fiyat ve sube/genel fiyat secimini denetler.
