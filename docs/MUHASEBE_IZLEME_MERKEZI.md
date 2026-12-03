# Muhasebe Izleme Merkezi

## Amac

Bu ekran muhasebe kaydi olusturmaz ve kaynak sistemlerde isaret degistirmez. Pavo/Shopigo, eski POS, Z raporu ve Mikro verilerini canli okuyarak ayni gunun kanitlarini yan yana getirir.

## Calisma sekli

- Worker, zamanlanmis yenileme ve Auth DB snapshot tablosu yoktur.
- Ekran acildiginda veya kullanici yenilediginde kaynak sorgulari dogrudan ve paralel calisir.
- Auth DB yalniz uygulamanin mevcut kullanici, rol ve yetki altyapisi icin kullanilir.
- Bir kaynak okunamazsa diger bolumler gosterilmeye devam eder; sorunlu bolum `SourceUnavailable` olur.
- Butun sorgular salt okunurdur. Ekrandan Mikro, Pavo veya POS verisi guncellenmez.

## Pavo ve Mikro eslestirmesi

Pavo kaydi Shopigo `AlinanSatislar` tablosundan okunur. Ayni fisin Mikro kanitlari:

1. `CARI_HESAP_HAREKETLERI`: Pavo fatura numarasi ve `PSF{depoNo}` seri bilgisiyle aranir.
2. `STOK_HAREKETLERI`: Ayni fatura numarasi ve seriyle stok hareketi aranir.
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

## Endpointler

- `GET /api/muhasebe-islemleri/izleme/gunluk-ozet`
- `GET /api/muhasebe-islemleri/izleme/pos-mikro-mutabakat`
- `GET /api/muhasebe-islemleri/izleme/z-rapor-yevmiye-mutabakat`

Ortak filtreler `date` ve istege bagli `warehouseNo` alanlaridir. Tum subeleri gormek icin kullanicida `muhasebe-islemleri.muhasebe-izleme-merkezi.all-warehouses` yetkisi bulunmalidir.
