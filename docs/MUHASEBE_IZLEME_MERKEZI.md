# Muhasebe Izleme Merkezi

## Amac

Bu ekran muhasebe kaydi olusturmaz ve kaynak sistemlerde isaret degistirmez. Pavo/Shopigo, eski POS, Z raporu ve Mikro verilerini canli okuyarak ayni gunun kanitlarini yan yana getirir.

## Calisma sekli

- Worker, zamanlanmis yenileme ve Auth DB snapshot tablosu yoktur.
- Kullanici Sorgula dediginde ilgili sekmenin kaynaklari canli okunur; bagimsiz okumalar paralel calisir.
- Auth DB; mevcut kullanici/rol altyapisina ek olarak gelen e-fatura, e-irsaliye gonderim ve AXATA hata kanitlari icin okunur.
- Bir kaynak okunamazsa diger bolumler gosterilmeye devam eder; sorunlu bolum `SourceUnavailable` olur.
- Butun sorgular salt okunurdur. Ekrandan Mikro, Pavo veya POS verisi guncellenmez.
- Donem raporlarinda `isComplete=false`, en az bir gerekli kaynagin okunamadigini belirtir. `warnings` sebebi aciklar. Sayisal sifirlar kaynagin bos olduguna dair kanit degildir.
- Eksik kaynakli karsilastirma `SourceUnavailable` olur; kapanis tamamlandi veya fatura Mikro'da eksik karari verilmez. Angular kesin toplam kartlarini ve Excel ciktisini kapatir, okunabilen detaylari gostermeye devam eder.
- Tarih, depo veya sekme degistirilince devam eden Angular istegi iptal edilir. Eski cevap yeni filtre adiyla gosterilmez.

## Pavo ve Mikro eslestirmesi

Pavo kaydi Shopigo `AlinanSatislar` tablosundan okunur. Ayni fisin Mikro kanitlari:

1. `CARI_HESAP_HAREKETLERI.cha_diger_belge_adi`: Shopigo UUID ile aranir. Fatura numarasi/seri yalniz aday kanittir, kesin UUID eslesmesi yerine gecmez.
2. `STOK_HAREKETLERI.sth_fat_uid`: bulunan cari hareketinin GUID degeriyle stok satirlari dogrulanir. Beklenen seri normal satis icin `PSF`, acik hesap icin `ONL`, iade icin `GPS` + depo numarasidir.
3. Kaynakta aktarildi isareti olsa bile iki Mikro kaniti bulunmadan kayit tamamlanmis sayilmaz.
4. Bos fatura numarasi, ayni fatura numarasinin tekrari ve farkli kasalarda ayni fis numarasi ayri uyari olarak raporlanir.

`take=0` tum eslesen kayitlari getirir. Liste siniri yalniz kullanici pozitif bir `take` degeri gonderirse uygulanir.

## Eski POS mutabakati

Eski POS toplamlari mevcut kasa hareket aktarimi servisinin canli karsilastirma sorgusundan gelir. Kaynak tutari, Mikro stok tutari ve Mikro cari tutari sube bazinda karsilastirilir.

## Z raporu ve yevmiye eslestirmesi

Z raporu `ZReportTotals` ve kasa-sube eslemesi `CashRegisterBranches` tablolarindan okunur. Mikro yevmiye kaniti `MUHASEBE_FISLERI` tablosunda aranir.

- Yeni kayitlarda beklenen belge numarasi ile Z numarasi birlikte dogrulanir.
- Eski kayitlarda Mikro belge sira numarasi farkli olabildigi icin sube ve Z numarasi yedek eslestirme olarak kullanilir.
- Ayni subede ayni Z numarasi birden fazla kaynak kaydinda varsa yedek eslestirme yapilmaz; yanlis fis baglanmasi engellenir.
- Kaynakta gonderildi gorunup Mikro yevmiye fisi bulunmayan kayit kritik olarak gosterilir.
- Gunluk ve donem sorgulari aktarim servisiyle ayni `fis_ticari_tip=2`, `fis_ticari_evraktip=63`, `fis_aciklama1='Z RAPORU'` kosullarini kullanir.

## Tahsilat ve banka

- Icmal tutarlari **Mikro `Summaries`** tablosundan tarih/depo/odeme tipi bazinda toplanir. Furpa'daki eski `Summaries` kaynak degildir.
- Odeme adi, cinsi ve cari hesabi **Furpa `PaymentTypes.PaymentTypeNo`** ile baglanir; katalog `Id` degeri kullanilmaz. Tanimlanmamis odeme tipi sessizce atlanmaz; kaynak kontrolu basarisiz olur. `500` nakit ozel satiri korunur.
- Icmal ve gider icin ayni tablo iki kez taranmaz. Tek gruplanmis okuma hem POS/yemek karti hem nakit gider hesaplamasini besler.
- Yemek/pazaryeri cari hareketleri yalniz ilgili hesap kodlari, secilen tarih ve ayni depo kapsaminda okunur. `cha_tip=1` alacak olarak dusulur, iptal satirlari alinmaz. Bu deger donem net hareketidir; banka ekstresi veya acilis dahil bakiye degildir.
- Ayni cari hesaba bagli POS/kupon gibi odeme tipleri birlikte karsilastirilir. Cari tutari ve ozet toplami iki kez sayilmaz.
- Banka valordaki coklu tanimlar tutarlari cogaltmaz. Valorlu tarih secilen bitis gunu ve tanimli gun sayisiyla uretilen bir tahmindir; gercek banka tahsilat kaniti degildir.

## KDV ve e-belge

- KDV karsilastirmasi hem vergi hem matrah farklarini kontrol eder; sifir oranli KDV'de de matrah farki uyari uretir. Mevcut 100 TL karsilastirma / 50 TL beklenen 391 esikleri korunur.
- Gelen fatura once UUID, sonra belge/VKN ve eski seri/sira yontemleriyle aranir. Iki tarafta mevcut VKN veya UUID uyusmuyorsa belge numarasi benzerligi eslesme sayilmaz. Mukerrer UUID baska bir fallback ile dogrulanmaz.
- Mikro okunamazsa gelen fatura `SourceUnavailable` kalir, eksik fatura sayacina eklenmez.
- Auth DB gelen fatura/e-irsaliye ve AXATA kayitlarinda ayri depo kolonu bulunmadigi icin bu bolumlerin mevcut global kapsami `warnings` ile aciklanir. Yoldaki stok, donemden bagimsiz son 90 gunun halen acik sevkleridir.
- Liste limitleri devam eder: gelen faturalarda en fazla 300 sorunlu + 300 eslesen; diger sorun listelerinde genellikle 250 satir. Ozet sayilari liste limitinden once hesaplanir; tam evrak arama ekrani yerine gecmez.

## Endpointler

- `GET /api/muhasebe-islemleri/izleme/gunluk-ozet`
- `GET /api/muhasebe-islemleri/izleme/pos-mikro-mutabakat`
- `GET /api/muhasebe-islemleri/izleme/z-rapor-yevmiye-mutabakat`
- `GET /api/muhasebe-islemleri/izleme/donem-analizi`
- `GET /api/muhasebe-islemleri/izleme/tahsilat-banka-mutabakat`
- `GET /api/muhasebe-islemleri/izleme/kdv-matrah-mutabakat`
- `GET /api/muhasebe-islemleri/izleme/ebelge-butunluk`
- `GET /api/muhasebe-islemleri/izleme/yevmiye-saglik`
- `GET /api/muhasebe-islemleri/izleme/yevmiye-detay`
- `GET /api/muhasebe-islemleri/izleme/stok-lojistik-etkisi`

Gunluk filtre `date`, donem filtresi `startDate`/`endDate` (dahil, en fazla 31 gun), ortak depo filtresi `warehouseNo` alanidir. Tum subeleri gormek icin kullanicida `muhasebe-islemleri.muhasebe-izleme-merkezi.all-warehouses` yetkisi bulunmalidir. Mevcut list/detail yetkileri degismemistir.

Bu duzeltmeler yeni tablo, indeks, worker veya terminal surumu gerektirmez. API ve Angular birlikte yayinlanmalidir; eski istemciler eklenen `isComplete` alanini yok sayabilir.
