# HKS entegrasyonu

API, Bakanligin Genel (8), Urun (6) ve Bildirim (10) SOAP islemlerini `/api/entegrasyon-islemleri/hks` altinda sunar. WSDL'den uretilmis istemciler `Services/ServiceReferences/Hks` dizinindedir. Islemler sunucu tarafinda izin verilen sabit metot listesiyle sinirlidir; istemci kendi SOAP metnini veya servis adresini gonderemez.

Resmi servis adresleri: `https://ws.gtb.gov.tr:8443/HKSGenelService`, `https://ws.gtb.gov.tr:8443/HKSUrunService`, `https://ws.gtb.gov.tr:8443/HKSBildirimService`. WSDL icin adresin sonuna `?wsdl` eklenir.

## Yetki ve ekran

Angular'da `Entegrasyon Islemleri > Hal Kayit Sistemi` ekrani bulunur. Sorgu alanlari ve coklu kayitlar formla doldurulur; SOAP/JSON bilgisi gerekmez. Yanitta islem kodu, hatalar ve sonuc alanlari okunabilir bicimde gosterilir. Yetkiler ayridir:

- `entegrasyon-islemleri.hks.page`: ekrana giris.
- `entegrasyon-islemleri.hks.references-view`: Genel ve Urun sorgulari.
- `entegrasyon-islemleri.hks.notifications-view`: Bildirim sorgulari.
- `entegrasyon-islemleri.hks.notifications-create`: `BildirimServisBildirimKaydet` islemi.

`GET /operations` yalniz kullanicinin yetkili oldugu islemleri dondurur. `POST /operations/{code}` her istekte islemin kendi yetkisini tekrar denetler. Yeni yetkiler mevcut sube rollerine otomatik verilmez. Canlida `StartupTasks:ApplyAuthMigrations` ve `SynchronizePermissionCatalog` kapaliysa `AddHksPermissions` Auth DB migration'i yayin sirasinda ayri uygulanmalidir.

## Kimlik bilgileri ve yayin

Kimlik bilgileri koda, Git ile izlenen `appsettings.json` dosyasina veya Angular'a yazilmaz. Ana dosyadaki `Hks:UserName`, `Hks:Password`, `Hks:ServicePassword` alanlari bos sablondur. Sunucu ortaminda `Hks__UserName`, `Hks__Password`, `Hks__ServicePassword` tanimlanabilir. Dosyayla yapilandirmada gercek degerler Git disindaki `appsettings.Production.json` dosyasinin `Hks` bolumunde; gelistirmede ise Git disindaki `appsettings.Local.json` dosyasinda tutulur. Bu dosyalar sir icerir; paylasilmaz veya zorla Git'e eklenmez. Uc degerden biri eksikse islemler ekranda kapali gorunur ve API SOAP istegi yapmaz. WSDL erisimi hesapla oturum acildigi anlamina gelmez; gercek hesapla sorgu testi yayin oncesi ayrica yapilmalidir.

`disabledReason` ve sorgu hatasi, yalniz eksik alanlarin adlarini belirtir: kullanici adi, HKS parolasi veya web servis sifresi. Dolu alanlarin degerleri donmez. `HKS etkin` anahtarini acmak kimlik bilgilerini tamamlamaz; bu uyari yetki eksikligi veya Bakanliktan gelen yanit degildir, istek gonderilmeden uretilir.

IIS yayininda bilgiler API'nin calistigi sunucu/islem ortaminda bulunmalidir. Masaustundeki `.env` dosyasi otomatik okunmaz; `appsettings.Local.json` ise yalniz Development ortaminda okunur. Ortam degiskenleri tanimlandiktan sonra yeni degerleri alacak sekilde IIS uygulamasinin yeniden baslatilmasi gerekir. HKS parolasi ve web servis sifresi ayri alanlardir; biri digerinin yerine varsayilmaz. Kimlikler tamamlaninca okuma islemleri acilabilir; bildirim kaydi anahtari kendiliginden acilmaz.

`API Ayarlari > Hal Kayit Sistemi` bolumunde iki anahtar bulunur: `HKS sorgulari etkin` (varsayilan acik) ve `HKS bildirim kaydi etkin` (varsayilan kapali). Bu ayarlar Auth DB override, surum kontrolu ve degisiklik gecmisiyle yonetilir. `Hks__Enabled` ve `Hks__EnableNotifications` dosya/ortam varsayilanlari olarak kalir; DB override varsa onu ezer. Kimlik bilgileri bu bolumde **gorunmez veya saklanmaz**. Genel anahtar kapaliysa tum HKS istekleri 503 ile engellenir.

KUNYENET halen HKS'ye bildirim gonderdigi icin bildirim kaydi **kapali kalmalidir**. KUNYENET yazicisi kapatilmadan API yazicisi acilmaz. Acilis sonrasi `BildirimServisBildirimKaydet` icin ayrica `notifications-create` yetkisi gerekir. Kayit istegi 1-100 satir ve her satirda benzersiz `UniqueId` ister. Angular formu her yeni satir icin kimligi bir kez olusturur ve hata sonrasinda korur. Bu koruma kalici idempotency kaydi degildir: zaman asimi veya baglanti kopmasinda sonucu belirsiz kayit HKS'den sorgulanmadan tekrar gonderilmez. Otomatik retry yoktur.

## Sozlesme

- `GET /api/entegrasyon-islemleri/hks/operations`: kod, servis, yetki, yazma/aktiflik, kapaliysa guvenli neden (`disabledReason`) ve ornek istek govdesi.
- `POST /api/entegrasyon-islemleri/hks/operations/{code}`: ornek govde doldurularak ilgili SOAP islemi calistirilir. Bildirim kaydi icin govde bir dizidir; diger islemler icin nesnedir.
- HKS yaniti `IslemKodu`, `HataKodlari` ve `Sonuc` alanlariyla korunur. SOAP HTTP 200 yaniti tek basina basari demek degildir.

HKS sorgusu ve KUNYENET verisi farkli kaynaklardir. Var olan kunye/etiket ekranlari KUNYENET/Furpa verisini okumaya devam eder; bu ekranlar HKS'ye otomatik bildirim gondermez.
