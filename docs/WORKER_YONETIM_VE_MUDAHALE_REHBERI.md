# Worker Yonetim ve Mudahale Rehberi

Kodla son karsilastirma: 23.12.2026.

Bu rehber, API icindeki arka plan servislerinin ne yaptigini ve sorun halinde
guvenli olarak nasil incelenecegini anlatir. Ayar adlari kodla eslestirilmistir;
ornek varsayilanlar canli ortamin etkin ayari olarak kabul edilmemelidir.

## 1. Ilk Bakilacak Yer

`Ayar Islemleri > Veritabani Izleme > Workerlar` ekranini acin.

1. Once verinin guncel oldugunu kontrol edin. Eski veri, workerin son durumunu kanitlamaz.
2. Sorunlu workerin kodunu, mevcut isini, son heartbeat ve son basarili calisma zamanini okuyun.
3. Son hatayi, bekleyen is sayisini ve en eski isin yasini inceleyin. Kuyruk olculmuyorsa bunu sifir is sanmayin.
4. Ilgili modulden gercek evrak/paket durumuna bakin; ayni saat ve `correlationId` ile loglari eslestirin.
5. Once baglanti, yetki, ayar veya kaynak veri sorununu duzeltin. Ardindan yalniz ilgili isi kontrollu tekrar deneyin.
6. Sonucu hedef sistemde dogrulayin. Sadece heartbeat gelmesi veya HTTP `200` alinmasi yeterli degildir.

**Onemli:** Workerlar API surecinin icinde calisir. Hepsi icin ayri Windows servisi
yoktur. Ekrandan SQL oturumu sonlandirmak, bir workeri durdurma yontemi degildir.

## 2. Ekrandaki Durumlar

| Gosterge | Anlami ve yapilacak kontrol |
| --- | --- |
| `Healthy` | Izlenen saglik kontrolleri normal. Her evragin basarili oldugu anlamina gelmez. |
| `Degraded` | Hata, gecikme veya dikkat isteyen kuyruk vardir. Son hata ve is ayrintisini inceleyin. |
| `Unhealthy` | Kritik surecte ciddi gecikme/saglik sorunu vardir. Bagimliliklari ve ilerlemeyi kontrol edin. |
| `Disabled` | Ilgili etkinlik kosulu kapali. Beklenen bir kapatma ise tek basina ariza degildir. |
| Veri guncel degil | Son okuma basarisiz/eski. Once izleme istegini ve API erisimini kontrol edin. |
| Kuyruk olculmuyor | Kuyruk istatistigi alinamamis. Kuyruk bos diye yorumlamayin. |

Bekleyen workerin heartbeat uretmesi normaldir. Uzun suren bir iste herhangi bir
ilerleme olmamasi ise ayrica incelenmelidir. Son basarili cevrim, cevrimde kontrol
edilen tum evraklarin basarili oldugu anlamina gelmez. Sayaclar API instance'ina
aittir; yeniden baslatmada sifirlanir. Birden fazla instance varsa hepsi incelenir.

## 3. Worker Envanteri

| Kod | Gorevi | Tetikleme / temel ayar |
| --- | --- | --- |
| `axata-synchronization-worker` | AXATA siparis, sevk ve kabul aktarim islerini yurutur. | Kuyruk; `AxataSynchronization.Enabled` ve `WorkerEnabled`. |
| `axata-synchronization-scheduler` | Zamani gelen AXATA gorevlerini kuyruga alir. | Yukaridakilere ek `SchedulerEnabled` ve gorev zamanlama ayarlari. |
| `trendyol-batch-follow-up` | Gonderilen katalog/fiyat/stok paketlerinin sonucunu takip eder. | `TrendyolGo:BatchFollowUpWorkerIntervalSeconds`. |
| `trendyol-branch-pos` | Fiyatlari sube PostgreSQL kasalarina aktarir. | Etkin `TrendyolGo:BranchPosPriceSync` ayarlari ve kasa aktarim kuyrugu. |
| `trendyol-price-stock-snapshot` | Magaza fiyat/stok onizleme onbellegini yeniler. | `TrendyolGo.Enabled`, onizleme istegi ve yenileme araligi. |
| `trendyol-queue-maintenance` | Sonuçlanmış işleri küçültür, geçmişi temizler ve tamamı güncel bir işte bulunan bekleyen kasa paketlerini devreder. | `TrendyolGo:QueueMaintenance`. |
| `edespatch-metadata-recovery` | Belirsiz e-irsaliye sonucunu dogrular, Mikro belge bilgisini tamamlar. | Bekleyen kalici kayitlarin periyodik kontrolu. |
| `safe-write-reconciliation` | Sonucu belirsiz create islemini Mikro'dan okuyarak dogrular. | `DatabaseMonitoring.Enabled` ve `SafeWriteReconciliationEnabled`. |
| `mikro-write-audit-reconciliation` | Mikro API yazma audit sonucunu dogrulanmis kayitlarla eslestirir. | `MikroApiWriteAudit.Enabled` ve `ReconciliationEnabled`. |
| `invoice-viewing-synchronization` | Uyumsoft fatura listesini secilen tarih araliginda senkronize eder. | Kullanici/zamanlayici istegi. Yeni fatura olusturmaz. |
| `invoice-viewing-scheduler` | Fatura senkronizasyonunu tanimli saatlerde kuyruga alir. | `FaturaGoruntuleme:AutomaticSynchronization`. |
| `operations-file-generation` | Terazi, urun/barkod/PLU, kasiyer, promosyon ve cari dosyalarini hazirlar. | Operasyon dosyasi hazirlama istegi. |
| `database-incident-collector` | SQL blokaj, uzun sorgu ve transaction bulgularini toplar. | `DatabaseMonitoring.Enabled`. |
| `api-file-log-maintenance` | API loglarını sıkıştırır ve saklama süresi dolanları temizler. [Kota ve disk uyarısı için müdahale](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/LOG_VE_PERFORMANS_IYILESTIRMELERI.md) | API başladıktan 30 saniye sonra, ardından saatlik. `Logging:File:Enabled` ve `MaintenanceEnabled` açık olmalı. |
| `api-runtime-settings-refresh` | Auth DB ayar surumunu kontrol edip etkin API ayarlarini yeniler. | Runtime konfigurasyon saglayicisi kayitliysa, yaklasik 10 saniyede bir. |

Bu envanter 14 `BackgroundService` sinifini kapsar. Runtime ayar saglayicisi
kurulu degilse son servis host edilmez. Her workerin ayri bir ac/kapat anahtari
yoktur; tabloda bulunmayan bir `Enabled` ayari eklemek servisi durdurmaz.

## 4. AXATA Aktarim Workeri

Kod: `axata-synchronization-worker`.

- **Belirti:** Evrak aktarilmiyor, ayni hata tekrar ediyor veya kuyruk buyuyor.
- **Kontrol:** Gorev kodu, is kimligi, depo, seri/sira, kaynak AXATA/Mikro kaydi ve son hata.
- **Ayar:** Entegrasyon ve worker acik olmali; ilgili `Tasks.{taskCode}.Enabled` kontrol edilmeli.
- **Mudahale:** Kaynak veri/baglanti duzeltildikten sonra ilgili gorevi tekrar deneyin; hedefte evragin olusup olusmadigini once kontrol edin.
- **Yapmayin:** API ile birlikte eski harici AXATA workerini calistirmayin. Eksik seriyi SQL ile rastgele tamamlamayin, incelemeye dusen evragi topluca tekrar gondermeyin.

Ornegin bos serili `.974` kaydi belgeye ozel veri sorunudur; tum workeri yeniden
baslatmak cozum degildir. Erteleme/manual inceleme mekanizmasini devre disi
birakmak ayni hatayi daha sik uretir. Gorev bazli ayrinti API deposundaki
`docs/AXATA_WORKER_GOREVLERI.md` belgesindedir: C03 firma iadesi, C4 ise 50 -> 51
depo transferidir. Bunlar birbirinin yerine kullanilmaz.

## 5. AXATA Zamanlayicisi

Kod: `axata-synchronization-scheduler`.

- **Belirti:** Elle baslatilan gorev calisiyor ama otomatik gorev gelmiyor.
- **Kontrol:** `Enabled`, `WorkerEnabled`, `SchedulerEnabled`, gorevin `Enabled`, `ScheduleEnabled` ve `IntervalMinutes` ayarlari; mevcut aktif is.
- **Mudahale:** Yalniz ilgili gorevin zamanlamasini duzeltin. Otomatik gorev kuyruga girdi mi, sonra worker aldi mi ayri kontrol edin.
- **Yapmayin:** Her polling cevriminde yeni evrak beklemeyin. Aktif is varken ikinci isi zorlamayin. Uretimde kapali sayim gorevini sorun cozmek icin acmayin.

`WarehouseOrderAutomation` ayri bir worker degil, create akisinin parcasidir.
Onun icin ikinci bir zamanlayici veya Windows servisi baslatilmaz.

> **Trendyol çalışma modu** — Aşağıdaki dört worker yalnız `DurableQueue` modunda başlar.
> `Direct` modunda listede görünmemeleri normaldir. Aktarım sonucu aynı istekte döner.
> Kesintide otomatik tekrar yoktur. [Mod değiştirme ve kontrol adımları](TRENDYOL_GO_ENTEGRASYONU.md#geçiş-ve-geri-dönüş).

## 6. Trendyol Paket Takibi

Kod: `trendyol-batch-follow-up`.

- **Belirti:** Trendyol'a gonderim yapildi ama paket bekliyor/kismen basarili gorunuyor.
- **Kontrol:** Paket kimligi, uzak servis sonucu, basarisiz urunler ve `trendyol_go_batch_follow_up_tasks` kuyrugu.
- **Ayar:** `BatchFollowUpWorkerIntervalSeconds`, paralellik ve cevrim buyuklugu takibi etkiler; Trendyol'a giden 1000'lik paket boyutuyla karistirmayin.
- **Mudahale:** Once mevcut paketin sonucunu okuyun, kimlik bilgisi/uzak servis veya urun hatasini duzeltin. Desteklenen tekrar islemini ilgili kayitta uygulayin.
- **Yapmayin:** Sonuc sorgusu hata verdi diye tum urunleri yeni paketle tekrar gondermeyin. Trendyol basarisini kasa aktariminin basarisi saymayin.

## 7. Trendyol Sube Kasa Aktarimi

Kod: `trendyol-branch-pos`.

- **Belirti:** Sira bekliyor, tekrar denenecek, baglanti yok veya erisim reddedildi.
- **Kontrol:** Gercek hedef IP/port, depo eslemesi, etkin kasa aktarim ayari ve `trendyol_go_branch_pos_price_sync_tasks` kaydi.
- **Ayar:** `TrendyolGo:BranchPosPriceSync` altinda paralellik, deneme araligi/limiti ve sube ortak bekleme ayarlari bulunur. Trendyol yonetimindeki etkinlestirme override'ini da kontrol edin; dosya tek kaynak olmayabilir.
- **Mudahale:** TCP erisimini ve PostgreSQL yetkisini ayri test edin. Baglanti duzeldikten sonra limiti dolan ilgili gorevi yeniden deneyin; kuyruk sonucunu kontrol edin.
- **Yapmayin:** Baglantisiz subenin gorevlerini silmeyin. `pg_hba.conf` icin herkese acik `trust` kurali eklemeyin. Paralelligi artirarak ag sorununu cozmeye calismayin.

Salt okunur baglanti testi, API'nin calistigi sunucudan ve etkin hedefle yapilir:

```powershell
$PosHost = Read-Host 'Etkin ayarlardaki sube PostgreSQL adresi'
$PosPort = [int](Read-Host 'Etkin ayarlardaki PostgreSQL portu')
Test-NetConnection -ComputerName $PosHost -Port $PosPort
```

`TcpTestSucceeded=False`: ag/VPN, hedef servis, dinleme adresi veya firewall
incelenir. Ping basarisizligi tek basina sunucunun kapali oldugunu kanitlamaz.
`no pg_hba.conf entry`: PostgreSQL'e ulasilmistir; DBA API sunucusunun IP'si,
veritabani, kullanici ve TLS kosuluna uygun dar erisim kuralini duzeltmelidir.

Farkli subeler paralel ilerleyebilir; ayni subenin islemleri siralanir.
Ortak bekleme, sube baglantisi duzelene kadar gereksiz denemeleri azaltir;
gorevleri silmez. `Parallelism=1` seri islemeye kontrollu geri donustur.

## 8. Trendyol Onizleme Onbellegi

Kod: `trendyol-price-stock-snapshot`.

- **Belirti:** Fiyat/stok onizlemesi eski veya yenileme bekliyor.
- **Kontrol:** Entegrasyon acik mi, magaza yenilemesi sirada/isleniyor/hata durumunda mi, son veri tarihi ne?
- **Ayar:** `PreviewRefreshIntervalSeconds` ve `PreviewWarmupStoreIds`.
- **Mudahale:** Yalniz ilgili magazanin onizlemesini yenileyin; kaynak fiyat/stok erisimini kontrol edin.
- **Yapmayin:** Tum magazalari surekli yenileyerek yuk olusturmayin. Onizleme yenilemesini Trendyol'a veya kasaya fiyat yazma olarak yorumlamayin.

## 9. Trendyol Kuyruk Bakimi

Kod: `trendyol-queue-maintenance`.

- Bekleyen ve çalışan sayaçları aktif işleri gösterir. Günlük stok kilidi gibi ürün retlerini Trendyol Go işlem takibinden inceleyin. Geçmiş hata sayısı tek başına worker arızası göstermez.
- API Ayarları → Trendyol Go → `QueueMaintenance` bölümünü kontrol edin. Başarılı işler ve sonuçlanmış Trendyol hataları varsayılan olarak 7 gün tutulur. Hata ayrıntıları 24 saat sonra küçültülür.
- Bağlantı sorunu yaşayan şubelerde `Superseded` durumundaki işin yerine geçen güncel kasa işini izleyin. Teslim edilemeyen kasa görevleri yaşa göre silinmez.
- `ManagementStorageEnabled=false` kasa teslimini durdurmaz. Bakım sorununda `QueueMaintenance.Enabled` kapatılabilir. Kuyruğu elle topluca silmeyin.
- [Saklama, devretme ve yeniden deneme kuralları](TRENDYOL_GO_ENTEGRASYONU.md#kuyruk-boyutu-ve-saklama-süreleri)

## 10. E-Irsaliye Sonuc Dogrulama

Kod: `edespatch-metadata-recovery`.

- **Belirti:** Gonderim sonucu belirsiz, Mikro e-irsaliye bilgisi tamamlanmamis veya kayit incelemede.
- **Kontrol:** `edespatch_submissions` durumu, UUID/FRM, Uyumsoft sonucu, Mikro kaydi ve ilk gonderim bilgisi birlikte incelenir.
- **Mudahale:** Bekleyen dogrulamanin sonucunu takip edin; baglanti/hesap sorunu varsa onu duzeltin. Yeniden gonderim ancak sistemin guvenli tekrar kosullariyla yapilir.
- **Yapmayin:** `Unknown` durumunu kesin basarisiz saymayin. Mikro isareti bos diye rezervasyonu silmeyin veya yeni UUID/FRM ile tekrar gondermeyin.

Otomatik serbest birakma, ardarda acik "bulunamadi" yanitlari ve sure/diger
kaynak kontrolleriyle yapilir; timeout bunun yerine gecmez. Guvenli tekrar
mevcut kimligi ve ilk istek icerigini korur. Hesap/icerik uyusmazligi veya eski
eksik istek bilgisi manuel inceleme gerektirebilir.

PDF uretim hatasi ayri bir goruntuleme sorunudur. Belgeyi tekrar gondermeyin;
mevcut PDF yolunu veya sunulan alternatif HTML gorunumunu kullanin.

## 11. Guvenli Yazma Dogrulama

Kod: `safe-write-reconciliation`.

- **Belirti:** Create sonucu belirsiz, cihazda bekleyen kayit veya uzun sure `Processing` kalan is var.
- **Kontrol:** Istek kimligi, modul, depo, seri/sira ve Mikro'daki gercek evrak; Guvenli Yazmalar inceleme gecmisi.
- **Ayar:** `DatabaseMonitoring.Enabled=true` ve `SafeWriteReconciliationEnabled=true` birlikte gerekir.
- **Mudahale:** Once **Yeniden dogrula** ile salt-okuma kontrolu yaptirin. Yeniden acma ancak onceki yazmanin olmadigi dogrulandiginda, ayni istek kimligi/icerigi korunarak degerlendirilir.
- **Yapmayin:** Yeni kimlikli create istegiyle tekrar denemeyin. Guvenli yazma kaydini iptal etmenin Mikro evragini iptal ettigini sanmayin.

Worker yeni create gondermez; var olan yazmanin sonucunu okur.
Tek adayda hata cikmasi kalan adaylarin kontrolunu durdurmaz. Hata bulunan
tur worker sagliginda basarili sayilmaz; sonraki tur zamanlamasi korunur.
**`DatabaseMonitoring.Enabled=false`, yalniz SQL olay toplamasini degil, bu
otomatik dogrulamayi da kapatir.** Genel izlemeyi kapatarak sorun gizlenmemelidir.

## 12. Mikro Yazma Audit Dogrulama

Kod: `mikro-write-audit-reconciliation`.

- **Belirti:** Audit kaydi bekliyor veya audit sonucu gercek evrakla uyusmuyor.
- **Kontrol:** Istek/audit kimligi, ilgili guvenli yazma sonucu ve Mikro geri okuma kaydi.
- **Ayar:** `MikroApiWriteAudit.Enabled`, `ReconciliationEnabled`, `ReconciliationIntervalSeconds` ve eski bekleyen kayit esigi.
- **Mudahale:** Baglantiyi/veri eslesmesini duzeltip sonraki dogrulamayi izleyin; bilinmeyen sonucu incelemeye yonlendirin.
- **Yapmayin:** Kaydi SQL ile basarili isaretlemeyin veya audit uyusmazligini gidermek icin evragi tekrar yazmayin.

Audit dogrulamasi eski eslesmeyen kayitlarda takilmaz: tarih ve kimlik
imleciyle sinirli gruplar taranir, sona gelindiginde basa donulur. Imlec
bellektedir; restart taramayi bastan baslatir, audit kayitlarini silmez.

## 13. Fatura Senkronizasyon Workeri

Kod: `invoice-viewing-synchronization`.

- **Belirti:** Fatura goruntuleme listesi guncel degil veya senkronizasyon ilerlemiyor.
- **Kontrol:** Aktif senkronizasyon, tarih araligi, Uyumsoft erisimi ve senkronizasyon ilerleme/hata bilgisi.
- **Mudahale:** Devam eden isi kontrol edin; gercekten bitmis/hata almis ise uygun tarih araligini yeniden senkronize edin.
- **Yapmayin:** Ust uste is baslatmayin. Liste senkronizasyonunu yeni fatura gonderimiyle karistirmayin. Sadece PDF hatasi icin tum listeyi yeniden esitlemeyin.

## 14. Fatura Zamanlayicisi

Kod: `invoice-viewing-scheduler`.

- **Belirti:** Manuel senkronizasyon calisiyor ama otomatik olan baslamiyor.
- **Kontrol:** `FaturaGoruntuleme:AutomaticSynchronization` altinda `Enabled`, `StartTime`, `EndTime`, `IntervalMinutes`, `RunAtEndTime`, `TriggerWindowMinutes`; sunucunun yerel saati/saat dilimi.
- **Mudahale:** Etkin takvimi duzeltin; aktif senkronizasyon varken yeni is baslatilmamasinin normal oldugunu dikkate alin.
- **Yapmayin:** Heartbeat araligini fatura senkronizasyon araligi sanmayin. API restart'inin kacirilan her saati kesin telafi edecegini varsaymayin.

## 15. Operasyon Dosya Hazirlama

Kod: `operations-file-generation`.

- **Belirti:** Dosya hazirlama bekliyor, hata aliyor veya indirme ciktisi bulunamiyor.
- **Kontrol:** Is kimligi, depo, dosya turu, kaynak sube/urun tanimlari, cikti dizini ve API calisma hesabinin dosya erisimi.
- **Mudahale:** Eksik veri veya dar kapsamli dizin yetkisini duzeltin; mevcut dosya/isin durumunu kontrol edip gerekirse yeniden hazirlatin.
- **Yapmayin:** Tum diske `Everyone` yazma yetkisi vermeyin. API restart'indan sonra eski is kimliginin bellekte mutlaka bulunacagini varsaymayin.

## 16. SQL Olay Toplayici

Kod: `database-incident-collector`.

Varsayılan olarak worker 15 saniyede bir örnek alır. Örnek alındığı sırada
en az 5 saniyedir kilit bekleyen veya en az 15 saniyedir çalışan istekler
olay listesine girer. İki örnek arasında biten istekler bu listede görünmeyebilir.
Yayında `DatabaseMonitoring` bölümünde `CollectionIntervalSeconds=15`,
`BlockingThresholdSeconds=5` ve `LongRunningThresholdSeconds=15` değerlerini
kontrol edin. Production dosyası veya API Ayarları varsayılanları ezebilir.

### Kısa beklemeleri araştırma

`DatabaseMonitoring.Enabled` açıkken barkod, ürün arama, Fiyat Gör ve etiket
detayı okumalarında 2 saniye, ortak stok kilidini alma ve kilit altındaki
yazma aşamalarında 5 saniye geçince API ayrı bir bağlantıyla ilgili oturuma
bakar. Her aşamada en fazla bir örnek alır. İşlem bitmişse veya iki tanı
bağlantısı zaten kullanımdaysa yeni sorgu bekletilmez. Bu eşikler asıl
işlemin zaman aşımını veya tekrar deneme kurallarını değiştirmez.

- Uyarı logunda `Mikro SQL bekleme örneği` ifadesini arayın. Aynı
  `CorrelationId` ile işlem sonucuna ve sürelerine bakın.
- Pozitif `EngelleyenSQL` değeri o andaki engelleyen oturumu gösterir.
  Oturum numaraları yeniden kullanılabilir. Olayın saatini, uygulamayı ve
  bilgisayarı birlikte karşılaştırın. Kaynak adı sorguda geçen bilinen
  nesnedir. Kilitlenen tabloyu tek başına kanıtlamaz.
- Tanı örnekleri dosya loguna yazılır. Ham SQL ve parametreler kaydedilmez.
  `Mikro bekleme örneği alınamadı` mesajında izleme bağlantısını ve DMV
  görünürlüğünü kontrol edin. Görünmeyen veya sona ermiş istekler için
  örnek çıkmayabilir. Bir örneğin gelmemesi işlemin hızlı olduğunu göstermez.

- **Belirti:** SQL olaylari guncellenmiyor veya yetki hatasi gorunuyor.
- **Kontrol:** `DatabaseMonitoring.Enabled`, son ornekleme tarihi, DB erisimi ve SQL Server surumune uygun DMV okuma yetkileri.
- **Mudahale:** DBA ile gereken en dar izleme yetkisini verin; collector ve guvenli yazma workerinin birlikte etkilenebilecegini kontrol edin.
- **Yapmayin:** Hemen `sysadmin`/`db_owner` vermeyin. Olay sayisi sifir diye uygulama hata loglarinin da bos oldugunu dusunmeyin. Blokaji anlamadan SQL oturumu sonlandirmayin.

Collector ornekleme yapar; kendisi otomatik SQL `KILL` uygulamaz.

## 17. API Ayar Yenileme

Kod: `api-runtime-settings-refresh`.

- **Belirti:** Ayar kaydedildi ama beklenen davranis degismedi; yenileme bekliyor/hata veriyor.
- **Kontrol:** Auth DB erisimi, ayar surumu, etkin deger ve degerin kaynagi; varsa tum API instance'larinin yenileme sonucu.
- **Mudahale:** Desteklenen ayari API Ayarlari ekranindan duzeltin; yaklasik 10 saniyelik yenileme cevrimi sonrasi etkin degeri tekrar okuyun. Hata varsa son iyi ayarin korunabilecegini dikkate alin.
- **Yapmayin:** Dosya degerini etkin deger sanmayin. Tum override tablosunu silmeyin. Sifreleri dokumana, loga veya destek mesajina eklemeyin.

Her konfigurasyon alani runtime yonetimine acik degildir. Ekranda desteklenmeyen
alanlar icin deployment ayari ve gerekirse kontrollu yeniden baslatma gerekir;
ornek olarak AXATA takvimini otomatik bu ekran yonetiyor varsayilmaz.

## 18. Yeniden Baslatmada Ne Olur?

| Veri / is | Beklenen etki |
| --- | --- |
| Worker heartbeat, sayaclar, mevcut is goruntusu | Bellektedir; yeni API surecinde yeniden olusur. |
| Trendyol paket ve sube kasa teslim kuyruklari | Kalici Auth DB kayitlari korunur; etkin workerlar durum/deneme kurallarina gore devam eder. |
| E-irsaliye rezervasyonlari, guvenli yazma ve audit kayitlari | Kalici kayitlar korunur; restart bilinmeyen islemi otomatik olarak basarisiz yapmaz. |
| AXATA calisan/bekleyen is kuyrugu | Bellektedir; ayni is kimliginin devam etmesi garanti degildir. Kaynak/hedef evrak ve kalici erteleme bilgisi kontrol edilir. |
| Fatura senkronizasyon kuyrugu ve ilerleme bilgisi | Bellekteki bekleyen is kaybolabilir; kaydedilmis faturalar bundan dolayi silinmez. |
| Operasyon dosyasi is kuyrugu | Bellektedir; cikti dosyasi ve mevcut is sonucu kontrol edilmeden tekrar baslatilmaz. |
| Trendyol onizleme onbellegi | Yeniden olusturulur; ilk goruntulemede yenileme gerekebilir. |

Yeniden baslatma ilk mudahale degildir. Zorunluysa once calisan isleri ve belirsiz
yazmalari kaydedin; hedef IIS site/application pool ve instance'i dogrulayin.
Planli kesintiyle yalniz ilgili API'yi yeniden baslatin. Sonrasinda hazirlik
kontrolunu, workerlarin kaydini, kritik kuyruklarin ilerlemesini ve ornek gercek
evragi dogrulayin. Eski dokumanlardaki port/pool adini kontrol etmeden kullanmayin.

## 19. Izleme Erisimi ve Yetki

Asagidakiler salt-okuma endpointleridir; yetkili oturumla kullanilir:

```text
GET /api/ayar-islemleri/veritabani-izleme/genel-bakis
GET /api/ayar-islemleri/veritabani-izleme/workerlar
GET /api/ayar-islemleri/veritabani-izleme/anlik
GET /api/ayar-islemleri/veritabani-izleme/olaylar?take=100
GET /api/ayar-islemleri/veritabani-izleme/guvenli-yazmalar
```

`list` ve `detail` yetkileri ayridir. Guvenli yazma mudahalesi icin
`ayar-islemleri.veritabani-izleme.resolve-safe-write`, SQL oturumu sonlandirmak
icin ayri `terminate-session` yetkisi gerekir. Gerekce ve denetim kaydi zorunludur.
SQL oturum kimligi tek basina yeterli degildir; yanlis/yeni oturumu sonlandirmaya
karsi kimlik kontrolu yapilir.

`/health/live` surecin ayakta oldugunu, `/health/ready` hazirlik kontrollerini
gosterir. Hazirlik hatasi yalniz worker kaynakli olmayabilir; DB/dosya erisimi de
incelenir. Anonim saglik cevabi workerin teknik hata ve is ayrintilarini acmaz.

## 20. Destek Icin Toplanacak Bilgi

- Ortam, API instance'i, saat ve saat dilimi.
- Worker kodu, mevcut is, son basari/hata zamani, kuyruk yasi.
- Depo, gorev/paket kimligi, evrak seri/sira veya `clientRequestId`.
- `correlationId`, ilgili log parcasi ve baglanti testi sonucu.
- Yapilan tekil mudahale, onceki/yeni ayar ve hedef sistemde dogrulanan sonuc.

Sifre, token, tam SOAP kimlik bilgisi veya toplu musteri verisi paylasmayin.
Bir ayari geri alirken sadece degistirdiginiz degeri onceki haline getirin ve
etkin surumu yeniden kontrol edin; tum ayarlari sifirlamayin.

## Ilgili Belgeler

- [Veritabani Izleme ve Worker Sagligi](VERITABANI_IZLEME_VE_WORKER_SAGLIGI.md)
- [API Runtime Ayar Yonetimi](API_RUNTIME_AYAR_YONETIMI.md)
- [Trendyol Go Entegrasyonu](TRENDYOL_GO_ENTEGRASYONU.md)

API deposunda ek kaynaklar: `docs/AXATA_WORKER_GOREVLERI.md`,
`docs/OPERASYON_HIZLI_MUDAHALE.md`, `docs/TERMINAL_GUVENLI_CREATE_AKISI.md`.
