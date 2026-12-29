# AXATA Worker Gorevleri

Bu dokuman, production ortaminda `AxataSynchronization:Tasks` altinda bulunan gorevlerin kisa kullanim ozetidir. Ayrintili teknik akis icin [AXATA_ENTEGRASYON_ALTYAPISI.md](AXATA_ENTEGRASYON_ALTYAPISI.md) dokumanina bakilabilir.

## Calisma Kosullari

Genel worker sagligi, yeniden baslatma riskleri ve guvenli sorun giderme icin
[Worker Yonetim ve Mudahale Rehberi](WORKER_YONETIM_VE_MUDAHALE_REHBERI.md) kullanilir.

Bir gorevin otomatik calismasi icin su ayarlarin birlikte acik olmasi gerekir:

- `AxataSynchronization.Enabled=true`
- `AxataSynchronization.WorkerEnabled=true`
- `AxataSynchronization.SchedulerEnabled=true`
- `Tasks.{taskCode}.Enabled=true`
- `Tasks.{taskCode}.ScheduleEnabled=true`

`IntervalMinutes=5`, gorevin yaklasik bes dakikada bir planlanmasi anlamina gelir. Ayni gorev halen calisiyorsa ikinci bir kopyasi kuyruga alinmaz.

Mikro -> AXATA siparis gorevleri (`C01`, `C02`, `G01`, `G02`) varsayilan olarak dort ayri tuketiciyle calisir. Bir siparis akisi uzadiginda diger hareket turleri onu beklemez. Tuketici sayisi `AxataSynchronization:OrderDispatchWorkerCount` ayariyla degistirilebilir.

## Mikro'dan AXATA'ya Giden Gorevler

| Gorev kodu | Hareket | Ne ise yarar? |
| --- | --- | --- |
| `firm-master-sync` | Firma master | Mikro cari ve adres degisikliklerini AXATA firma kartlarina aktarir. |
| `product-master-sync` | Urun master | Mikro stok, barkod, birim ve temel urun bilgilerini AXATA urun kartlarina aktarir. |
| `issued-warehouse-order-sync` | C01 | Merkez depo `50`den subelere verilen depo siparislerini AXATA cikis siparisi olarak gonderir. |
| `received-company-order-sync` | C02 | Mikro'daki alinan firma/musteri siparislerini AXATA cikis siparisi olarak gonderir. Tum depolar taranir. |
| `warehouse-inbound-order-sync` | G02 | Subeden merkez depo `50`ye gelecek depo siparislerini AXATA giris siparisi olarak gonderir. |
| `company-receiving-sync` | G01 | Merkez depo `50` icin verilen firma/satinalma siparislerini AXATA giris siparisi olarak gonderir. |

Siparis AXATA'ya basariyla ulastiginda Mikro kaynak satirlari gonderildi olarak isaretlenir. Ayni belge AXATA'da zaten varsa ikinci siparis olusturulmaz; Mikro bayragi mevcut AXATA kaydiyla uzlastirilir.

Basarili C01, C02, G01 ve G02 siparis gonderimleri Belge Akis Takibine `AXATA Siparisi Gonderildi` adimiyla yazilir. Kaynak ve hedef depolar fiziksel hareket yonunde kaydedilir.

### Kısmi sipariş aktarımını önleme

- C01, C02, G01 ve G02 için manuel gönderim ve worker aynı kontrolleri kullanır. Mikro sipariş listesi ve detayı tamamlanmış kayıtları okur.
- Gönderimden hemen önce API, hazırlanan evrakı Mikro satırlarıyla yeniden karşılaştırır. Satır kimliği, stok, miktar veya depo/cari değişirse gönderim durur.
- AXATA yanıtından sonra çıkışlar ENT000/ENT001, girişler ENT013_MST/ENT013 üzerinden doğrulanır. Eksik veya farklı içerik başarı sayılmaz.
- API, Mikro satırlarını yeniden kontrol eder ve yalnız pakete giren satır kimliklerini işaretler. Doğrudan veritabanı yolunda son kontrol ve işaretleme tek kısa işlemde yapılır. AXATA yanıtı beklenirken Mikro kilidi tutulmaz.
- Uyuşmazlıkta evrak numarasıyla Mikro ve AXATA satırlarını karşılaştırın. Gönderim işaretlerini elle topluca değiştirmeyin. AXATA’da mevcut ve eşleşen kayıt tekrar gönderilmeden doğrulanabilir. Bu kontrol geçmişte tamamen işaretlenmiş siparişleri yeniden açmaz.

### G01 Siparislerinde Seri Kontrolu

- Firma siparisi liste anahtari, detay sorgusu ve AXATA G01 mal kabul donusu ayni seri kuralini kullanir: `null`, bos veya yalniz bosluk olan seri desteklenmez.
- Mikro'daki serisiz siparis listeden gizlenmez. G01 onizlemesi depo, cari ve sira bilgisiyle acik uyari gosterir; diger siparislerin onizlemesi devam eder.
- Canli G01 worker bu belgeyi AXATA'ya gondermez, seri atamaz ve Mikro'da gonderildi isaretlemez. Hata altyapi kesintisi degil, belge verisi sorunu olarak mevcut retry tablosuna kaydedilir.
- Yeniden deneme ilk hatada 15 dakika, ikinci hatada 1 saat, devaminda 6 saattir. `DocumentRetryState.Enabled` kapatilirsa kalici erteleme uygulanmaz. `ManualReviewAfterFailureCount` sinirinda otomatik deneme durur; varsayilan sinir 12'dir.
- Seri duzeltildiginde yeni `seri.sira` kimligi eski serisiz bekleme kaydina takilmaz. Eski kayit bir Mikro evraki degildir; siparis silinmez veya yeniden numaralanmaz.
- `.974` gibi serisiz AXATA donusunden otomatik mal kabul olusturulmaz. Serisiz siparise destek acilacaksa gonderim, anahtar ve donus eslestirmesi birlikte ele alinmalidir; yalniz detay kontrolunu kaldirmak yeterli degildir.
- Dry-run/onizleme retry kaydi yazmaz. Genel `ArgumentException` siniflandirmasi ve diger AXATA gorevlerinin hata davranisi degistirilmez.

## AXATA'dan Mikro'ya Gelen Gorevler

| Gorev kodu | Hareket | Ne ise yarar? |
| --- | --- | --- |
| `c01-outbound-delivery-import` | C01 | AXATA'da hazirlanan merkez depo cikis sevkini Mikro'da depolar arasi sevk hareketine cevirir. |
| `c02-outbound-delivery-import` | C02 | AXATA firma sevkini Mikro firma satis/sevk hareketine aktarir ve siparis teslim miktarini gunceller. |
| `c03-outbound-delivery-import` | C03 | AXATA legacy firma iadesini Mikro firma iade hareketine aktarir. |
| `c04-outbound-delivery-import` | C4 | AXATA legacy 50 -> 51 transferini Mikro tip 2 depolar arasi sevk fisine aktarir; tip 17 nakliye/mal kabul akisi degildir. |
| `g01-inbound-atf-import` | G01 | AXATA firma mal kabul/ATF satirlarini Mikro firma mal kabul hareketine aktarir. |
| `g02-inbound-delivery-import` | G02 | AXATA depo mal kabulunu Mikro'daki ilgili bekleyen sevk ve siparisle eslestirerek kabul eder. |

Mikro yazimi tamamlanmadan AXATA belgesi tamamlandi olarak isaretlenmez. AXATA'da sadece basligi bulunan, henuz satiri veya miktari olusmamis belgeler hata sayilmaz ve batch kotasini tuketmez; satirlari hazir olunca sonraki turda otomatik islenir.

Basarili C01, C02, C03, C4, G01 ve G02 Mikro belge islemleri Belge Akis Takibine AXATA dis belge numarasiyla yazilir.

C01 kaynagindaki Mikro siparisi sonradan silinmisse worker fiziksel AXATA cikisini atlamaz. Mevcut Mikro sevki depo/stok/miktar ve AXATA sequence iziyle bulunamazsa otomatik yeni siparis acmadan baglantisiz sevk fisi yazar; mevcut fis varsa yalniz AXATA kuyrugunu kapatir.

## Sayim Gorevi

| Gorev kodu | Hareket | Ne ise yarar? | Production durumu |
| --- | --- | --- | --- |
| `inventory-count-sync` | Dynamic Census | AXATA `vw_stok_duzeltme` sayim/duzeltme kayitlarini Mikro stok hareketine aktarir ve `ENT011` durumunu gunceller. | Kapali |

Bu gorev production ayarinda `Enabled=false` ve `ScheduleEnabled=false` oldugu icin otomatik calismaz. Acilmasi ayri bir operasyon karari olmalidir.

## WarehouseOrderAutomation

`WarehouseOrderAutomation` bir scheduler gorevi degildir; kullanicinin sevk veya iade kaydi sirasinda calisan otomasyondur.

Production davranisi:

- Hedef depo `50` olan siparissiz depolar arasi sevkte otomatik `F50.{sira}` giris siparisi olusturur.
- Hedef depo `50` olan depo iadesinde otomatik `F50.{sira}` giris siparisi olusturur.
- Hareket ile siparis ayni veritabani transaction'i icinde yazilir.
- Olusan siparisi `warehouse-inbound-order-sync` daha sonra AXATA'ya G02 olarak gonderir.

## Kuyruk ve Hata Davranisi

- C01, C02, G01 ve G02 siparis gonderimleri oncelikli kuyrukta ve birbirini beklemeyen ayri tuketicilerde calisir.
- Ayni gorevin ikinci kopyasi aktifken kuyruga alinmaz; belge bazli SQL kilidi ve AXATA readback kontrolu cift gonderimi engeller.
- Sevk/mal kabul donusleri genel hatta, firma ve urun master gorevlerinden once calisir.
- Bir belgenin veri hatasi ayni gorevdeki diger belgeleri durdurmaz.
- Gecici altyapi veya baglanti hatasi sonraki zamanlanmis turda yeniden denenir.
- Belgeye ozel veri sorunu kalici retry tablosunda tutulur: ilk hata sonrasi 15 dakika, ikinci hata sonrasi 1 saat, devaminda 6 saat arayla yeniden denenir.
- Basarili belge retry kaydindan kaldirilir.
- Tek gorevin calisma ust siniri production ortaminda 10 dakikadir.

## Production Ozeti

- Firma ve urun master: acik.
- C01/C02/G01/G02 siparis gonderimleri: acik.
- C01/C02/C03/C4/G01/G02 Mikro donusleri: acik.
- Dinamik sayim: kapali.
- Eski Windows worker: kapali kalmalidir. Yalniz API icindeki worker calismalidir.
