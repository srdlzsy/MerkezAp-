# Veritabani Izleme ve Worker Sagligi

Worker bazinda ayar, sorun teshisi ve guvenli mudahale icin
[Worker Yonetim ve Mudahale Rehberi](WORKER_YONETIM_VE_MUDAHALE_REHBERI.md) kullanilir.

## Kapsam

`Ayar Islemleri > Veritabani Izleme` ekranindaki SQL verisi sunucu genelindeki kullanici oturumlarini kapsar. Basliktaki Mikro veritabani baglanti veritabanidir; diger veritabanlarindaki root blocker oturumlari gizlenmez. Aktif istek, blokaj ve transaction sayilari anliktir, gunluk toplam degildir.

Genel durum; SQL, kayitli workerlar, acik SQL olaylari ve guvenli yazma incelemelerini birlestirir. Olaylar tum uygulama loglari degil, periyodik SQL olcumlerinde yakalanan bulgulardir. SQL olay toplama kapali veya hataliysa ilgili workerin durumu ve son basarili calismasi incelenmelidir.

## Izlenen Surecler

API'deki 14 BackgroundService ortak izlemeye baglidir. API ayar yenileme servisi yalniz ilgili runtime konfigurasyon saglayicisi etkinse host edilir.

| Surec | Gorevi |
| --- | --- |
| AXATA worker | Siparis ve aktarim kuyruklarini isler; mevcut is, son is ve cozulmemis gorev hatalarini raporlar. |
| AXATA zamanlayici | Etkin AXATA gorevlerini zamanina gore kuyruga alir. |
| Trendyol paket takibi | Katalog/fiyat/stok paketlerinin sonucunu izler. |
| Trendyol sube kasa aktarimi | Fiyatlari sube PostgreSQL kasalarina aktarir; farkli subeler paralel islenebilir. |
| Trendyol fiyat/stok onbellegi | Magaza onizleme verilerini yeniler. |
| Trendyol kuyruk bakimi | Tamamlanan kuyruklarin payloadlarini kucultur ve eski basarili kayitlari temizler. |
| E-irsaliye sonuc dogrulama | Uyumsoft sonucu belirsiz kayitlari ve Mikro metadata tamamlamasini takip eder. |
| Guvenli yazma dogrulama | Bekleyen create sonucunu salt-okuma ile dogrular; yeni create yapmaz. |
| Mikro yazma audit dogrulama | Yazma audit durumunu dogrulanmis sonucla esler. |
| Fatura senkronizasyonu | Fatura goruntuleme kayitlarini secilen tarih araliginda yeniler. |
| Fatura zamanlayici | Otomatik fatura senkronizasyonunu tanimli saatlerde siraya alir. |
| Operasyon dosya hazirlama | Depo operasyon dosyalarini olusturur. |
| SQL olay toplayici | Uzun sorgu, blokaj ve acik transaction olaylarini kaydeder. |
| API ayar yenileme | Auth DB ayar surumunu kontrol eder; degisiklik varsa aktif ayarlari yeniler. |

## Durum ve Detaylar

- Worker acik/kapali durumu, aktivite, heartbeat, son basari/hata, hata metni ve onerilen aksiyon gosterilir.
- Dongu ile izlenen servislerde son baslangic/bitis, sure, basarili/hatali dongu sayisi ve varsa islenen adet bulunur. Zamanlayicilarda her alanin dolu olmasi beklenmez.
- Dongunun basarili olmasi butun evraklarin basarili oldugu anlamina gelmez. Trendyol paket ve kasa kuyruklarindaki basarisiz, kismi basarili ve hata alip tekrar bekleyen gorevler ayri sayilir.
- Trendyol kuyruk ozeti mevcut worker dongusunde en fazla 30 saniyede bir, yalniz sayac ve son hatali gorev alanlariyla okunur. Urun payload JSON'lari okunmaz; her tarayici yenilemesi yeni kuyruk sorgusu olusturmaz.
- Kuyruk envanteri bulunmayan servisler icin `queueMetricsAvailable=false` doner; ekran bunlari bos kuyruk gibi gostermek yerine `Kuyruk olculmuyor` yazar.
- Bilincli bekleme sirasinda heartbeat korunur. Islem calisirken sahte heartbeat uretilmez; takilan islem kendi stale esigini asarsa dikkat ister.
- Worker detaylari bu API prosesine aittir. Yeniden baslatmada dongu sayaclari sifirlanir; kalici kuyruklar silinmez. Birden fazla API instance'i varsa her biri kendi runtime durumunu raporlar.
- Kapali servis gorunur kalir, fakat yalniz kapali oldugu icin genel durumu bozmaz. Hic worker kaydi yoksa durum saglikli kabul edilmez.

## Ekran Yenileme ve Guvenli Yazmalar

- Yenileme araligi `DatabaseMonitoring:UiRefreshSeconds` ayarindan gelir. Gizli tarayici sekmesinde sorgulama durur; devam eden ozet istegiyle ikinci istek cakistirilmaz.
- Okuma hatasinda onceki veriler korunur ama `Veri Guncel Degil` uyarisi gosterilir. Basarili okuma uzun sure gelmezse de eski durum saglikli gibi sunulmaz.
- Acik olan olay, guvenli yazma veya sonlandirma gecmisi listesi yenilenir. Guvenli yazma filtreleri duzenleniyorsa otomatik yenileme bunlari kendiliginden uygulamaz.
- Varsayilan guvenli yazma listesinde tum `Processing` kayitlari yastan bagimsiz gorunur. Basarisiz kayitlar icin mevcut 24 saatlik operasyon penceresi korunur. Acik tarih/status/arama filtreleriyle gecmise erisilebilir.
- Liste, istek ve cevap JSON'larini degil yalniz ekranda kullanilan alanlari okur. Mevcut 500 kayit ust siniri korunur.

## Yetki ve Guvenlik

Listeleme, detay/gecmis, guvenli yazma inceleme ve SQL oturumu sonlandirma yetkileri ayridir. Oturum sonlandirma otomatik yapilmaz; oturum kimligi ve kullanici gerekcesi kontrol edilir, audit tutulur. Guvenli yazma iptali Mikro evrakini iptal etmek degildir.

Anonim `/health/ready` cevabinda worker icin yalniz kod, durum, etkinlik ve dikkat bayragi bulunur; hata metni, aktivite ve is ayrintilari bu adreste yayinlanmaz. Izleme verisi guncel degilken arayuz oturum sonlandirma ve guvenli yazma inceleme aksiyonlarini devre disi birakir.

Bu guncelleme yeni tablo, migration veya yeni create/yazma kurali eklemez. Mevcut aktarim boyutlari, paralellik, retry ve evrak dogrulama kurallari korunur.
