# Geçmiş yayın incelemesi • 18 Aralık 2026

Bu kayıt geçmiş sürümlerin karar ve gözlemlerini korur. Yeni yayında [güncel listeyi](CANLIYA_GECIS_KONTROL_LISTESI.md) kullanın. Aşağıdaki risk durumları ve sürüm numaraları o döneme aittir.

Son dokuman kontrolu: 2026-12-18.

2026-12-18 API bakim notu: SKT raf kontrolu decimal alt/ust sinirlari sunucu kulturunden bagimsiz dogrulanir; Shopigo gunluk raporunda alt sorgu iceren toplama iki asamali hale getirildi; degismemis ve kesin seri/sira cakismasi istekleri ilk 5 dakika boyunca Mikro/Auth DB'yi yeniden yormadan ayni 409 karariyla cevaplanir. Yeni endpoint, request alani, migration veya istemci zorunlulugu yoktur. Angular mevcut sayisal `quantity` sozlesmesiyle, Terminal `1.1.117+2117` mevcut `EditAndRetry` davranisiyla uyumludur.

## Karar

Genel proje icin kosulsuz "canliya hazir" onayi verilmedi. Guvenli create/readback, ayni icerigin farkli istek kimligiyle tekrar yazilmasini engelleme, worker gorunurlugu ve API sozlesmesi testleri tamamlandi; ancak Mikro Desktop gecisinin harici adimlari ve asagidaki acik riskler canli sorumlusunca dogrulanmalidir. Bu dosya yayin oncesi kontrol kapisidir, canli smoke testi yapildigi anlamina gelmez.

## Bu surumde duzeltilenler

- Kritik create akislarinda Mikro API timeout/istemci kopmasi sonrasi readback, kullanici HTTP token'ina bagli olmayan sunucu token'iyle 180 saniyeye kadar devam eder.
- Ayni kullanici, operasyon, depo ve mantiksal payload farkli `clientRequestId` ile tekrar gonderilirse kalici Auth DB koordinasyonu ve SQL application lock ikinci Mikro yazimini engeller.
- Son 6 saatte dogrulanmis ayni payload varsayilan olarak onceki sonucu oynatir. Gercekten ayri yeni evrak yalniz onceki kayit `Completed` iken acik kullanici onayi ve `forceCreateNew=true` ile acilabilir.
- `Processing`, belirsiz sonuc ve manuel inceleme durumlari `forceCreateNew` ile asilamaz. ProblemDetails icindeki `relatedClientRequestId`, UI'nin hangi eski istegi sorgulayacagini belirtir.
- Verilen depo ve firma siparisleri de `offline-sync/{clientRequestId}`, trace tabanli readback ve tam satir dogrulamasi kapsamina alindi.
- Mikro API audit trace anahtari saklanir; guvenli yazma `Completed` oldugunda uygun eski `Unknown` audit kaydi `RecoveredAfterUnknown` durumuna uzlastirilabilir.
- Firma mal kabulde belirsiz sonuc korumasi `Database` ve `MikroApi` rotalarinda aynidir; readback sonucu kesinlesmeden ayni mantiksal create yeniden yurutulmez.
- Urun dagitimi, POS muhasebe, manav mal kabul ve AXATA dinamik sayim `Database` yazilari da commit/icerik readback'i ile dogrulanir. AXATA kaynak satirlari ortak SQL kilidi icinde yeniden kontrol edilerek iki rotada da paralel duplicate engellenir.
- AXATA worker hata/atlama nedenleri ve belge akis olaylari izleme ekraninda gorunur; kuyruk sinirli calisir ve tamamlanan isler temizlenir.
- Mikro Desktop sema farklari icin eski DB'ye ozel model kolon/index bagimliliklari kaldirildi; Production hedef dogrulamasi yanlis DB ile acilisi engeller.

- Firma sevki/iadesi, zayiat/masraf ve virman kurtarmasi tam satir setini orijinal istekle karsilastirir. Eksik set basari sayilmaz; farkli icerik manuel inceleme gerektirir.
- Ham Mikro API response'u tek basina basarili create cevabi uretmez. Readback basarisizsa ayni id korunur; belirsiz sonuc sonrasi ikinci create yapilmaz.
- Bizim API'de trace ile olusturulan firma e-irsaliyesi, Completed create ve orijinal satir eslesmesi olmadan gonderilmez. Tracesiz eski evraklar local create kaydi aranmadan mevcut legacy kontrollerinden gecer.
- Manuel inceleme karari error_code/retryable ile kalici tutulur. Ayni id ile yeniden create/otomatik recovery engellenir. Farkli payload ile yapilan yanlis retry, dogru orijinal istegi manuel inceleme durumuna cevirmez.
- Failed kaydi yeniden sahiplenme revision tabanli optimistic concurrency ile tek kazananli hale getirildi. Eski bir istek yeni sahipligi veya Completed kaydi hata ile ezemez.
- Rezervasyon oncesi dogrulama hatalari `Failed` olarak kalici tutulur. POST
  cevabi kaybolursa status endpointi `404` yerine kesin hata ve
  `EditAndRetry` karari dondurur; Mikro yazimi baslatilmaz.
- Dogrudan `STOK_HAREKETLERI` yazan ana akislar, runtime bayragi acikken SQL
  application lock ile instance'lar arasi tek yazim sirasinda koordine edilir.
  Bayrak kapatilarak migration veya binary rollback olmadan eski davranisa
  donulebilir.

## Zorunlu migration

Mevcut Auth DB, repodaki son migration'a kadar guncel olmalidir. Bu surum icin ozellikle:

- `20261014063235_DeduplicateSuccessfulDocumentCreatedEvents`
- `20261015113823_AddMikroApiAuditTraceKey`

Onceki guvenli recovery temeli: `20261002111146_HardenOfflineCreateRecovery`.

`mobile_offline_sync_requests` tablosuna su alanlar eklenir:

| Alan | Amac |
|---|---|
| `error_code` | Sabit hata sinifi |
| `retryable` | Manuel inceleme kararinin kalici korunmasi |
| `revision` | Eszamanli guncellemelerde tek kazanan kontrolu |

Migration ayrica eski Failed kayitlarinda bilinen `The existing Mikro document does not match the requested document content.` mesaji bulunanlari manuel inceleme olarak isaretler. Tum eski hata metinlerini anlamsal olarak siniflandirmaz. Mevcut Completed kayitlari ve Mikro evraklari topluca degistirilmez; gecmiste yanlis basarili sayilanlar ayri incelenmelidir.

Yerel `appsettings.Production.json` dosyasinda `StartupTasks:ApplyAuthMigrations=false`. Canlida override yoksa uygulama acilirken migration otomatik uygulanmaz. Sadece DLL yayinlamak yeterli degildir.

2026-10-02'de migration, `MIKRO-SUNUCU` uzerindeki `FurpaMerkezDb` Auth DB'ye tek transaction olarak uygulandi. Once `COPY_ONLY`, checksum'li yedek alindi ve `RESTORE VERIFYONLY` basarili oldu. Sonraki kontrolde migration history kaydi ile `error_code`, `retryable`, `revision` kolonlari dogrulandi. `mobile_offline_sync_requests` durum sayilari degismedi: Failed 137, Processing 25, Completed 2137. Eski hata metniyle eslesen backfill adayi 0 idi. Bu yalniz schema migration'idir; yeni kodun IIS'e yayini ve canli smoke testi ayri adimdir.

Yayin sirasi:

1. Auth DB yedegini ve geri donus prosedurunu dogrula; mevcut migration seviyesini kontrol et.
2. Yazma trafigini durdur, devam eden istekleri bitir ve eski uygulamanin tum instance/worker'larini kapat. Eski ve yeni binary'yi ayni kuyruga birlikte yazdirma; eski binary revision kontrolunu bilmez.
3. Yetkili ortamda gozden gecirilmis migration'i Auth DB'ye uygula. Bu adim 2026-10-02'de tamamlandi.
4. Tum instance'lari yeni binary ile yayinla. Yeni kolonlar ve migration history kaydi dogrulandi; yeni kodun IIS yayini ve canli smoke testi ise bu calismada yapilmadi.
5. Kontrollu test ortaminda asagidaki smoke testlerini gecir; ardindan onayli canli pilotu ac.
6. 409 errorCode, readback bekleme yasi, NeedsReview ve kuyruk hatalarini izle.

Geri donuste kolonlari korumak veri kaybini azaltir; ancak eski binary'ye donmek guvenlik duzeltmelerini de geri alir. Eski binary ile yazma trafigi acilmamali. Migration Down hata kararlarini siler; rutin rollback olarak kullanilmamali.

## Acik yayin riskleri

Genel rapor: [Proje Genel Incelemesi](../outputs/proje_genel_inceleme_2026-10-02.md).

| Risk | Bu surumde durum | Yayin oncesi gereken |
|---|---|---|
| API rotasinda MAX+1 seri/sira yarisi | Acik | Kalici rezervasyon/koordinasyon ve paralel cihaz testi |
| Istemci rolu pasifken genel role fallback | Acik | Fail-closed duzeltmesi ve yetki regresyon testi |
| Anonim legacy kopru | Acik | Guvenilir servis kimligi/ag siniri; Origin/CORS tek basina yeterli degil |
| TrustAllNetworks ile terminal IP kontrolu | Acik | Gercek proxy listesi, hop limiti ve dogrudan erisim kisiti |
| Eski POS fiyat gorevinin yeniyi ezmesi | Kapandi | Surum/tarih siralamasi eklendi; canli pilotta eski gorevin yeni fiyati ezmedigi izlenmeli |
| Kesin Uyumsoft reddinin Unknown kalmasi | Acik | Ret/belirsiz ayrimi ve operasyonel inceleme |
| Operasyon kuyrugunun sinirsiz buyumesi | Kapandi | Kuyruk bounded ve tamamlanan isler temizleniyor; uygulama restartinda kalici kuyruk olmadigi operasyon notu olarak korunmali |
| Mikro Desktop gecisinde iki DB'ye bolunme | Acik | Mikro API firma eslemesi, Furpa prosedur referanslari ve Production publish ayni bakim penceresinde `MIKRO_DESKTOP_GECIS_REHBERI.md` ile uygulanmali |

Yerel production dosyasinin gercek sunucu ayarlariyla ayni oldugu varsayilmamali. Ortam degiskenleri, IIS/proxy, dis servis yetkileri ve DB izinleri canli sorumlusu tarafindan dogrulanmali. Bu calismada ayarlar otomatik degistirilmedi.

## UI API dokumani

[UI_API_DOKUMANI.md](UI_API_DOKUMANI.md) ve
[E_FATURA_E_IRSALIYE_SERVIS_DOKUMANI.md](E_FATURA_E_IRSALIYE_SERVIS_DOKUMANI.md)
bu degisiklikler icin guncellendi.

- Yeni zorunlu JWT request alani yok; terminal kodu degistirilmedi.
- Guvenli retry icin `clientRequestId` ve payload snapshot'i ayni kalir.
- `MIKRO_DOCUMENT_CONTENT_MISMATCH` + `retryable=false`: tekrar gonderme yok, yeni id ile ayni fisi yeniden olusturma yok; yetkili incelemesi.
- `MIKRO_WRITE_OUTCOME_UNCONFIRMED` / `MIKRO_WRITE_IN_PROGRESS`: ayni id/body ile kontrollu retry; ikinci Mikro create degil readback.
- Ekrani kapatmak/vazgecmek backend islemini iptal etmez. Pending kayit silinmez.
- Legacy `expectedLineCount` orijinal kaydedilen satir listesinden gelir; gecici Mikro sonucundan uretilmez.
- Create conflict karari ile e-irsaliye `status=NeedsReview` ayni state degildir. Ilki create/recovery 409 sozlesmesi, ikincisi gonderilmis e-belgenin isaretleme/icerik incelemesidir.
- Manuel incelemeyi kaldiran yeni yonetim endpointi bu surumde yoktur. UI boyle bir route varsaymamali.

Degisen akislar icin dokuman yeterli entegrasyon bilgisini icerir. Tum kayitli API sozlesmesi 2026-11-11'de test hostunda ApiExplorer/Swagger ile uretilen 810 method/route ve 770 JSON model uzerinden dogrulandi; tam makine referansi `API_SOZLESME_REFERANSI.md` ve `API_SOZLESMESI.json` dosyalarindadir. Bu kontrol canli endpointlere business istek atmaz; canli smoke/onay ayri kalir. Bilinen rol fallback siniri, legacy guvenlik siniri ve Mikro Desktop harici gecis adimlari dokumana acikca eklendi.

## Testler ve smoke matrisi

Otomatik test komutu:

```powershell
$env:FURPA_RUN_LOCALDB_TESTS = 'true'
dotnet test FurpaMerkezApi.sln --no-restore --verbosity quiet
```

LocalDB testi yalniz Windows'ta bu bayrakla calisir; uygulama connection string'lerini kullanmaz. Kendine ozel gecici DB olusturur, yeni migration'i uygular, iki baglantida paralel retry'i dogrular ve kendi DB'sini temizler.

2026-12-16 sonucu: 1.442 basarili (1.138 Infrastructure + 304 WebApi), 0 basarisiz, 2 atlanan. Atlanan testler gercek SQL Server/LocalDB entegrasyonu isteyen senaryolardir. Otomatik paket gercek Mikro/Uyumsoft servisine yazma yapmaz.

Ek dogrulamalar: WebApi `dotnet publish --configuration Release --no-restore` basarili. EF `has-pending-model-changes` kontrolunde migration disinda bekleyen model degisikligi yok. Bu kontroller uygulamayi canli sunucuda baslatmaz.

Yayin oncesi entegrasyon ortaminda dogrulanacaklar:

| Senaryo | Beklenen |
|---|---|
| Firma sevki/iadesi, zayiat/masraf, virman tam readback | Tek evrak, tam satirlar, basarili response |
| Mikro satirlari parca parca gorunur | Erken basari yok; tamamlanana kadar belirsiz sonuc |
| Ayni sayida farkli stok/miktar/birim veya fazla satir | 409, sabit mismatch kodu, tekrar yazma yok |
| Timeout sonrasi ayni id/body tekrar edilir | Mevcut evrak toparlanir; yeni evrak yazilmaz |
| Manuel inceleme sonrasi uygulama restart + ayni POST | Ayni non-retryable karar; create yok |
| Ayni Failed istege iki cihazdan eszamanli retry | Yalniz bir execute |
| Firma e-irsaliyesi create tamamlanmadan istenir | Uyumsoft'a gonderilmeden engellenir |
| Legacy trace'siz belge | Dogru expectedLineCount ile mevcut akis korunur |
| Web/terminal ayni hesap, farkli clientType | Oturumun dogru yetki seti; acik fallback riski ayrica kapatilmali |
| Gonderimden sonra Mikro metadata gecikir | Tekrar e-belge gonderilmez; durum/PDF dogru gosterilir |

Bu smoke matrisi canlida henuz calistirilmadi. Otomatik test basarisi tek basina canliya cikis onayi degildir.
