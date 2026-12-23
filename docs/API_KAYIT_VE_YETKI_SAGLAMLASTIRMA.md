# API Kayit ve Yetki Saglamlastirma

Bu duzenlemeler mevcut endpoint, istek ve yanit alanlarini korur. Yeni tablo,
migration veya zorunlu istemci surumu gerektirmez. Angular ve terminal
guncellenmeden API yayinlanabilir.

## Kayit ve Tekrar Gonderim

- Firma sevk/iadesi ve stok fisinde SQL execution strategy yeniden calisirsa,
  yeni seri/sira uretilmeden once ayni istek izinin kaydi aranir. Normal ilk
  denemeye bu sorgu eklenmez.
- Sevk, depo iadesi ve firma hareketi kurtarmasi, e-irsaliye gonderiminin
  degistirebildigi hareket tarihine bagli degildir. Islem turu, kaynak depo,
  istek izi ve mevcut icerik dogrulamalari korunur.
- Yeni istek kimligiyle gelen ayni icerik onceki tamamlanmis kayda
  yonlendirilirse, alias kaydinda ilk belgenin istek izi korunur. Sayim ve
  virman dahil kurtarma callback'leri saklanan istegi kullanir.
- Firma siparisi ve firma mal kabulde istemcinin gonderdigi icerigin kimligi,
  sunucunun hesapladigi fiyat/iskonto snapshot'undan ayridir. Ayni istegin
  tekrarinda ilk snapshot kullanilir. Eski kayitlarda yalniz sunucu tarafindan
  belirlenen fiyat alanlari karsilastirma disinda tutulabilir; stok, miktar,
  cari, depo ve diger istek alanlari ayni kalmalidir. Manuel fiyat degisikligi
  ayni istek kimligiyle kabul edilmez.

## Eski Teknik Bekleyen Kayitlar

Varsayilan bekleme suresi 24 saattir ve ilk sunucu kaydindan hesaplanir.
Yalniz `Failed + retryable=true + SAFE_WRITE_RETRY_ALLOWED` durumundaki
istekler, sonraki durum kontrolunde Mikro'da belge bulunmadigi tekrar
dogrulanirsa otomatik kapatilir. Ayni istegin POST tekrari da yeni yazim
baslatmaz. Basarili, sonucu belirsiz, kismi veya manuel inceleme gerektiren
kayitlar bu kuralla kapatilmaz.

Yanit `Cancelled`, `SAFE_WRITE_UNWRITTEN_EXPIRED`, `ClearCancelled` olur;
mevcut Angular/terminal teknik bekleyen kaydi temizler. Normal taslaklar,
gonderilmemis offline islemler ve Mikro belgeleri silinmez. Auth DB'de istek
ve `AutoExpireUnwritten` audit gecmisi korunur. Yeni tablo/indeks gerekmez.
API Ayarlari > Veritabani Izleme uzerinden kapatilabilir veya sure
degistirilebilir; ayrinti [ayar rehberindedir](API_RUNTIME_AYAR_YONETIMI.md).

## Kaydetme Kurallari

Firma mal kabul kaydi `sto_malkabul_dursun` / `sdp_malkabuldursun`, firma
siparisi kaydi `sto_siparis_dursun` / `sdp_sipdursun` degerlerini mevcut ortak
dogrulama sorgusunda kontrol eder. Depo ozelindeki dolu deger genel stok
degerinin onune gecer; bu davranis barkod cozumleme ile aynidir. Siparis
blogu mal kabul blogu olarak kullanilmaz. Model/kaynak depo, sifir kabul ve
otomatik iade kurallari ayri olarak calismaya devam eder.

SKT tekrar gonderiminde ayni istek kimligi icin depo, kullanici, stok, barkod,
not ve SKT/miktar satirlari karsilastirilir. Farkli icerik
`409 CLIENT_REQUEST_PAYLOAD_MISMATCH` ile reddedilir; baska subenin kaydi
donulmez. Liste ozetleri SQL'de hesaplanir; tarih/durum filtreleri ve sonuc
siniri uygulanmadan tum parti/aksiyon gecmisi bellekte yuklenmez.

## Yetkiler

Gelen token'in rolu ve depo kapsami, Auth DB'deki guncel istemci profiliyle
yenilenir. Profil her istek icin sorgulanmaz; iki dakika onbellekte tutulur.
Kullanici veya rol duzenlemesi ayni instance'taki onbellegi hemen gecersiz
kilar. Diger instance'larda degisiklik en gec profil onbellek suresinde gorulur.
Pasif kullanicinin profili yenilendiginde istek anonim hale gelir ve korumali
endpoint'e erisim verilmez.

Mevcut `Direct` e-irsaliye acil yolu korunur: gecerli Administrator token'iyle
e-irsaliye istegi Auth DB profil yenilemesine baglanmaz. Bu modda bu yolun
yetkisi token'in suresi boyunca gecerlidir. Normal moddaki yetki yenileme
garantisi bu acil yol icin gecerli degildir.

## Trendyol ve Ayarlar

Trendyol siparis fatura tutari sorgusunda sube kullanicisi icin once paket
sunucudan okunur; paketin hem `orderId` hem `storeId` bilgisi dogrulanir.
Angular, `/orders/{orderId}/invoice-amount` istegine `packageId` query alani
ekler. Paket kimligi siparis kimliginden farklidir. Parametre verilmezse
eski kimlik yalniz ayni siparis ve magaza sunucudan dogrulanabilirse kabul
edilir. Tum depolara yetkili kullanicinin mevcut yolu degismez. Bu akista
API ve Angular birlikte yayinlanir; terminal guncellemesi gerekmez.

Trendyol batch takip gorevi islenirken goreve ozel SQL session application
lock tutulur. `NextAttemptAtUtc` suresi dolsa bile baska instance ayni gorevi
es zamanli isleyemez. Kilit bir tablo transaction'i degildir; kullanici
sorgularini veya baska batch gorevlerini veritabani genelinde siraya sokmaz.

Ayar kaydi DB'ye yazilip calisan instance'a uygulanamazsa API basarili
uygulama yaniti yerine `API_RUNTIME_SETTING_REFRESH_PENDING` doner.
[API_RUNTIME_AYAR_YONETIMI.md](API_RUNTIME_AYAR_YONETIMI.md) rehberi izlenir.

## Yeniden Deneme ve Izleme

Virman ve depo iadesi SQL yaziminda commit cevabi kaybolursa, execution
strategy'nin ikinci denemesi ayni istek izinden belgeyi kontrol eder.
Bulunan belge geri donulur; ikinci evrak olusturulmaz. Normal ilk denemeye
ek sorgu eklenmez; mevcut transaction ve icerik uyumu kontrolleri korunur.

Mikro API audit dogrulamasi tarih ve kimlikle sinirli gruplar halinde
donusumlu tarama yapar. Eslesmeyen eski kayitlar yeni kayitlarin kontrolunu
engellemez. Tarama sona ulasinca basa doner; API yeniden baslayinca imlec
sifirlanir. Audit silinmez; yeni tablo veya indeks gerekmez.

Guvenli yazma dogrulamasinda bir kayit hata verirse diger adaylar yine
kontrol edilir. Tur sonunda hata varsa worker sagligi basarili gosterilmez;
sonraki tur mevcut zamanlamayla devam eder.

Angular token yeniledikten sonra islem `400/403/409/500` hatasi verirse
kullanici oturumdan atilmaz. Yenileme sirasindaki ag/sunucu hatalari da
oturumu temizlemez. Gecersiz yenileme kimligi veya yenilenen token ile
tekrarlanan `401` durumunda mevcut cikis davranisi korunur.
