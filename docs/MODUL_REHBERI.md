# Modül rehberi

[Doküman haritası](README.md) · [Tüm controller bağlantıları](#koddan-üretilen-rota-dizini) · [İlk kurulum](../README.md) · [API alanları](API_SOZLESME_REFERANSI.md) · [Arızaya müdahale](OPERASYON_HIZLI_MUDAHALE.md)

## Bir ekranı kodda bulmak

1. Tarayıcının Ağ sekmesinden veya terminal hata kaydından HTTP yöntemini, yolu, depo numarasını ve `correlationId` değerini alın. Token ve müşteri verilerini notlara eklemeyin.
2. Aşağıda rota kökünü arayın. Örneğin `kasa-islemleri` altında **YeniKasaAnalizleriController** bağlantısını açın. Metot üzerindeki yetkiyi, depo çözümlemesini ve çağrılan servisi okuyun.
3. [Application](../src/FurpaMerkezApi.Application/Modules) altında istek ve yanıt tiplerini, [Infrastructure](../src/FurpaMerkezApi.Infrastructure/Modules) altında aynı modülün sorgusunu bulun. Bir arayüzün hangi sınıfa bağlandığı [servis kayıtlarında](../src/FurpaMerkezApi.Infrastructure/DependencyInjection/ServiceCollectionExtensions.cs) görülebilir.
4. Angular'da `src/app/core/api/module-services` ve `src/app/docs/tasks` altında rota veya metodu, terminalde `lib/features` altında ilgili işlemi arayın. Alanların kullanımını [UI rehberinde](UI_API_DOKUMANI.md) kontrol edin.
5. [API testleri](../tests/FurpaMerkezApi.WebApi.Tests) ile erişim ve HTTP yanıtını, [altyapı testleri](../tests/FurpaMerkezApi.Infrastructure.Tests) ile sorgu ve iş kurallarını kontrol edin. Yeni filtreyi tek depo ve tüm depolar yetkileriyle ayrı deneyin.

## Ekrana göre başlangıç noktası

| İş | Veriyi nerede aramalı? | İlk kontrol ve rehber |
|---|---|---|
| Giriş, kullanıcı, rol ve cihaz | AuthDb kullanıcı, oturum ve izin kayıtları | İstemci tipi, etkin rol, görev, eylem ve depo kapsamını birlikte kontrol edin. [Yetki kataloğu](YENI_MENU_YETKI_MIGRATION_REHBERI.md) · [Cihaz ölçümleri](TERMINAL_CIHAZ_IZLEME.md) |
| Ana sayfa ve operasyon takibi | Mikro evrakı, AuthDb belge akışı ve etkin AXATA görevleri | Kart ve detayda tarih aralığı, yön ve depo aynı olmalı. Ana sayfada tarih verilmezse bugün dahil 30 gün. [Panel kaynakları](DEPO_OPERASYON_PANELI_VERI_KAYNAKLARI.md) |
| Arama ve barkod | Mikro stok kartı, barkod ve birim | Stok kodunu metin olarak tutun. Terazi barkodunda miktar ve birimi beraber kontrol edin. [Örnekler](BARKOD_COZUMLEME_VE_ARAMA_REHBERI.md) |
| Depo ve firma siparişleri | Mikro `DEPOLAR_ARASI_SIPARISLER` ve `SIPARISLER` | Gönderen/alıcı depo, sipariş yönü, onay ve teslim edilen miktarı ayırın. [Depo önerisi](DEPO_ONERILEN_SIPARIS.md) · [Firma önerisi](FIRMA_ONERILEN_SIPARIS.md) |
| Depolar arası sevk, kabul ve iade | Mikro stok hareketleri, sipariş bağlantısı ve e-irsaliye | Seri/sıra yanında kaynak, nakliye, hedef ve satır kimliklerini karşılaştırın. Eksikte kabul sonucu ile fark iadesinin sonucunu ayrı okuyun. [Kabul ve fark](DEPO_MAL_KABUL_BARKOD_VE_FARK_IADESI.md) |
| Firma mal kabul, sevk ve iade | Mikro stok/cari hareketleri ve kaynak belge | Firma, belge no, birim ve satırların yönü önemlidir. Şüpheli gönderimde önce mevcut kaydı arayın. [Firma kabulü](FIRMA_MAL_KABUL_SENARYO.md) · [Kayıt kuralları](CREATE_EKRANLARI_IS_KURALLARI_OZETI.md) |
| Sayım, virman, zayiat, masraf ve et parçalama | Mikro hareketleri, ek satırlar ve sayım kayıtları | Tip, giriş/çıkış deposu ve birim kontrolünden sonra yeniden okuma sonucunu inceleyin. [Parçalama ve maliyet](ET_PARCALAMA_MALIYET_VE_TEKRAR_DENEME.md) |
| SKT ve stok anomalileri | AuthDb raf gözlemleri ve Mikro hareketleri | Rafta sayılan miktarı, ürünün tahmini kalanından ayrı gösterin. [SKT](SKT_RAF_KONTROLU.md) · [Anomaliler](STOK_ANOMALI_MERKEZI.md) |
| Etiket ve promosyon | Furpa etiket belgesi, Mikro fiyat/geçmiş, Shopigo kampanya tanımları | Fiyat listesi, depo ve kampanya koşulunu kontrol edin. Aynı belge içinde ürün tekrarlanabilir. Tekrar koruması gönderim içindir. [Etiket geçişi](ETIKET_BELGESI_TEKRAR_KORUMASI.sql) · [Promosyonlar](SHOPIGO_PROMOSYON_YONETIMI.md) |
| Kasa ciroları, yeni kasa ve POS | Shopigo yeni kasa satışları, eski kasa ciro kaynakları, Furpa POS eşlemeleri | Önce kaynak ve gün, sonra fiş, ödeme, iade ve tanımsız ödeme kırılımlarını karşılaştırın. [Yeni kasa](YENI_KASA_ANALIZLERI.md) · [POS ve banka](KASA_POS_BANKA_ICMAL_VERI_AKISI.md) |
| İcmal, banknot ve muhasebe | Aktif Mikro yazma veritabanında `Summaries`, banknot, çek ve cari hareketler. Furpa'da ödeme tanımları | Aynı isimli tabloları sunucu ve veritabanı adıyla ayırın. [Z / rapor no](KASA_SAYIMI_ICMAL_YETKI_Z_RAPORU_REHBERI.md) · [Mutabakat](MUHASEBE_IZLEME_MERKEZI.md) |
| Fatura ve e-irsaliye | Mikro evrakları, AuthDb işlem durumu, Uyumsoft yanıtı | PDF arızası, gönderim sonucu ve Mikro eşleşmesi ayrı kontrol edilir. [E-belge](E_FATURA_E_IRSALIYE_SERVIS_DOKUMANI.md) · [Fatura gönderimi](FATURA_GONDERIM_SISTEMI.md) |
| AXATA senkronizasyonu ve depo kokpiti | Mikro sipariş ve hareketleri, AXATA başlık ve detayları | Bir belgenin satır kimlikleri ve miktarlarını iki tarafta karşılaştırın. Yalnız gönderim bayrağına göre yeniden sevk oluşturmayın. [Görev kodları](AXATA_WORKER_GOREVLERI.md) |
| Trendyol Go | Mikro kaynak verisi, mağaza eşlemesi, Trendyol paket sonucu ve şube kasası | Paket satırlarının kabulü ile şube kasasına yazmayı ayrı kontrol edin. Kuyruk kalıcılığı seçilen moda bağlıdır. [Aktarım](TRENDYOL_GO_ENTEGRASYONU.md) |
| Manav, künye, HKS | Kasa/ürün, sevk belgeleri, künye kayıtları ve dış servis | Bildirimden önce hangi sistemin gönderim yaptığını kontrol edin. [Manav](MANAV_KASA_SIPARIS_SEVK_AKISI.md) · [HKS](HKS_ENTEGRASYONU.md) |
| Raporlar, fiyat ve evrak düzeltme | Raporun kendi sorgusu ve gerçek evrak kaynağı | Tarih alanı, iadelerin yönü, KDV, sonuç limiti ve depo kapsamını kontrol edin. [Stok raporları](STOK_RAPORLARI_KONTROL_VE_DONEM_KARSILASTIRMA.md) · [Fiyat geçmişi](MIKRO_FIYAT_DEGISIKLIKLERI.md) |
| Ayarlar, duyuru, öneri ve arka plan işleri | İlgili yönetim controller'ı, AuthDb, etkin ayarlar ve loglar | Listeleme ve yönetim yetkilerini ayırın. [API ayarları](API_RUNTIME_AYAR_YONETIMI.md) · [Worker rehberi](WORKER_YONETIM_VE_MUDAHALE_REHBERI.md) |

## Örnek inceleme • Şubeler görünmüyor

`GET /api/kasa-islemleri/yeni-kasa-analizleri/subeler` için önce kullanıcının tek depoya mı bağlı olduğunu kontrol edin. Angular tek depoda listeyi istemez. Çoklu depoda `403` varsa Yeni Kasa Analizleri liste yetkisini ve oturum profilini kontrol edin. `200 []` gelirse Shopigo şube kaydındaki silinme durumuna ve depo numarasına bakın. Liste kapsam bazında 60 saniye tutulur. Ciro aktarımına yazma yetkisi vermek gerekmez.

```powershell
git grep -n "GetSubelerAsync" -- "*YeniKasaAnalizleri*.cs"
dotnet test tests/FurpaMerkezApi.WebApi.Tests --filter "FullyQualifiedName~YeniKasaAnalizleriControllerTests"
```

<!-- BEGIN AUTO-GENERATED MODULES -->
## Koddan üretilen rota dizini

960 HTTP işlemi, 858 yol ve 1005 JSON şeması. Aynı yolun GET ve POST işlemleri ayrı sayılır. Alternatif yollar dahildir. Sağlık kontrolleri ayrıca Program.cs içinde tanımlıdır.

Her satırda aynı kök altındaki bir controller için bir örnek yol bulunur. Tüm yöntem ve yetkiler için [sözleşmede](API_SOZLESME_REFERANSI.md) yolu arayın.

| Rota kökü | Kod | İşlem | Örnek yol |
|---|---|---:|---|
| `/` | [Program](../src/FurpaMerkezApi.WebApi/Program.cs) | 1 | `/` |
| `arama-islemleri` | [AramaIslemleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AramaIslemleri/AramaIslemleriController.cs) | 12 | `/api/arama-islemleri/cariler` |
| `auth` | [AuthController](../src/FurpaMerkezApi.WebApi/Controllers/AuthController.cs) | 6 | `/api/auth/me` |
| `ayar-islemleri` | [ApiAyarlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/ApiAyarlari/ApiAyarlariController.cs) | 5 | `/api/ayar-islemleri/api-ayarlari` |
| `ayar-islemleri` | [B2BAyarlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/B2BAyarlari/B2BAyarlariController.cs) | 11 | `/api/ayar-islemleri/b2b-ayarlari/cariler` |
| `ayar-islemleri` | [CihazlarController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/Cihazlar/CihazlarController.cs) | 6 | `/api/ayar-islemleri/cihazlar` |
| `ayar-islemleri` | [KasaPosTerminalleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/KasaPosTerminalleri/KasaPosTerminalleriController.cs) | 14 | `/api/ayar-islemleri/kasa-pos-terminalleri` |
| `ayar-islemleri` | [KasiyerlerController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/Kasiyerler/KasiyerlerController.cs) | 5 | `/api/ayar-islemleri/kasiyerler` |
| `ayar-islemleri` | [ShopigoPromotionsController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/YeniKasaYonetimi/ShopigoPromotionsController.cs) | 14 | `/api/ayar-islemleri/yeni-kasa-yonetimi/promosyonlar` |
| `ayar-islemleri` | [SoforlerController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/Soforler/SoforlerController.cs) | 5 | `/api/ayar-islemleri/soforler` |
| `ayar-islemleri` | [SubeAyarlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/SubeAyarlari/SubeAyarlariController.cs) | 6 | `/api/ayar-islemleri/sube-ayarlari` |
| `ayar-islemleri` | [TerminalCihazlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/TerminalCihazlari/TerminalCihazlariController.cs) | 3 | `/api/ayar-islemleri/terminal-cihazlari` |
| `ayar-islemleri` | [VeritabaniIzlemeController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/VeritabaniIzleme/VeritabaniIzlemeController.cs) | 12 | `/api/ayar-islemleri/veritabani-izleme/anlik` |
| `ayar-islemleri` | [YeniKasaYonetimiController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/AyarIslemleri/YeniKasaYonetimi/YeniKasaYonetimiController.cs) | 28 | `/api/ayar-islemleri/yeni-kasa-yonetimi/stok-ara` |
| `duzeltme-islemleri` | [MikroEvrakDuzenlemeController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/DuzeltmeIslemleri/MikroEvrakDuzenleme/MikroEvrakDuzenlemeController.cs) | 47 | `/api/duzeltme-islemleri/mikro-evrak-duzenleme/cariler` |
| `entegrasyon-islemleri` | [HksController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/EntegrasyonIslemleri/Hks/HksController.cs) | 2 | `/api/entegrasyon-islemleri/hks/operations` |
| `entegrasyon-islemleri` | [PosMuhasebeAktarimiController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/EntegrasyonIslemleri/PosMuhasebeAktarimi/PosMuhasebeAktarimiController.cs) | 21 | `/api/entegrasyon-islemleri/pos-muhasebe-aktarimi` |
| `entegrasyon-islemleri` | [TrendyolGoController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/EntegrasyonIslemleri/TrendyolGo/TrendyolGoController.cs) | 62 | `/api/entegrasyon-islemleri/trendyol-go` |
| `entegrasyon-islemleri` | [UyumsoftEFaturaController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/EntegrasyonIslemleri/UyumsoftEFatura/UyumsoftEFaturaController.cs) | 20 | `/api/entegrasyon-islemleri/uyumsoft/e-fatura` |
| `entegrasyon-islemleri` | [UyumsoftEIrsaliyeController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/EntegrasyonIslemleri/UyumsoftEIrsaliye/UyumsoftEIrsaliyeController.cs) | 17 | `/api/entegrasyon-islemleri/uyumsoft/e-irsaliye` |
| `fatura-islemleri` | [FaturaGonderimiController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/FaturaIslemleri/FaturaGonderimi/FaturaGonderimiController.cs) | 10 | `/api/fatura-islemleri/fatura-gonderimi` |
| `fatura-islemleri` | [FaturaGoruntulemeController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/FaturaIslemleri/FaturaGoruntuleme/FaturaGoruntulemeController.cs) | 11 | `/api/fatura-islemleri/fatura-goruntuleme` |
| `green-grocer` | [GreenGrocerOperationsController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/GreenGrocer/Operations/GreenGrocerOperationsController.cs) | 8 | `/api/green-grocer/operations/ozet` |
| `green-grocer` | [GreenGrocerOrdersController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/GreenGrocer/Orders/GreenGrocerOrdersController.cs) | 1 | `/api/green-grocer/orders` |
| `green-grocer` | [GreenGrocerProductCasesController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/GreenGrocer/ProductCases/GreenGrocerProductCasesController.cs) | 8 | `/api/green-grocer/product-case-profiles` |
| `green-grocer` | [GreenGrocerReportsController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/GreenGrocer/Reports/GreenGrocerReportsController.cs) | 12 | `/api/green-grocer/reports` |
| `home` | [HomeDuyurularController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OrtakIslemler/Duyurular/DuyurularController.cs) | 3 | `/api/home/duyurular` |
| `home` | [HomeSikayetOneriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OrtakIslemler/SikayetOneri/SikayetOneriController.cs) | 3 | `/api/home/sikayet-oneri` |
| `home` | [HomeWarehousePrioritiesController](../src/FurpaMerkezApi.WebApi/Controllers/HomeWarehousePrioritiesController.cs) | 2 | `/api/home/depo-oncelikleri` |
| `iade-islemleri` | [DepoIadeleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/IadeIslemleri/DepoIadeleri/DepoIadeleriController.cs) | 20 | `/api/iade-islemleri/depo-iadeleri` |
| `iade-islemleri` | [FirmaIadeleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/IadeIslemleri/FirmaIadeleri/FirmaIadeleriController.cs) | 8 | `/api/iade-islemleri/firma-iadeleri` |
| `integrations` | [AxataSenkronizasyonuController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/EntegrasyonIslemleri/AxataSenkronizasyonu/AxataSenkronizasyonuController.cs) | 120 | `/api/integrations/axata-sync` |
| `kasa-islemleri` | [BanknotTakipleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/BanknotTakipleri/BanknotTakipleriController.cs) | 4 | `/api/kasa-islemleri/banknot-takipleri` |
| `kasa-islemleri` | [BirlikKartSorgulamaController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/BirlikKartSorgulama/BirlikKartSorgulamaController.cs) | 3 | `/api/kasa-islemleri/birlik-kart-sorgulama/detay` |
| `kasa-islemleri` | [EtiketBelgeleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/EtiketBelgeleri/EtiketBelgeleriController.cs) | 12 | `/api/kasa-islemleri/etiket-belgeleri` |
| `kasa-islemleri` | [KasaCiroAktarimiController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/KasaCiroAktarimi/KasaCiroAktarimiController.cs) | 2 | `/api/kasa-islemleri/kasa-ciro-aktarimi/subeler` |
| `kasa-islemleri` | [KasaCirolariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/KasaCirolari/KasaCirolariController.cs) | 12 | `/api/kasa-islemleri/kasa-cirolari` |
| `kasa-islemleri` | [KasaHareketAktarimiController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/KasaHareketAktarimi/KasaHareketAktarimiController.cs) | 41 | `/api/kasa-islemleri/kasa-hareket-aktarimi/durum` |
| `kasa-islemleri` | [KasaSayimlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/KasaSayimlari/KasaSayimlariController.cs) | 30 | `/api/kasa-islemleri/kasa-sayimlari` |
| `kasa-islemleri` | [KunyeEtiketYazdirmaController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/KunyeEtiketYazdirma/KunyeEtiketYazdirmaController.cs) | 1 | `/api/kasa-islemleri/kunye-etiket-yazdirma` |
| `kasa-islemleri` | [ManavKunyeEtiketYazdirmaController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/ManavKunyeEtiketYazdirma/ManavKunyeEtiketYazdirmaController.cs) | 2 | `/api/kasa-islemleri/manav-kunye-etiket-yazdirma/kod-listesi` |
| `kasa-islemleri` | [ManavMalKabulVeEtiketController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/ManavMalKabulVeEtiket/ManavMalKabulVeEtiketController.cs) | 21 | `/api/kasa-islemleri/manav-mal-kabul-etiket/stocks` |
| `kasa-islemleri` | [YeniKasaAnalizleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/KasaIslemleri/YeniKasaAnalizleri/YeniKasaAnalizleriController.cs) | 10 | `/api/kasa-islemleri/yeni-kasa-analizleri/subeler` |
| `kullanici-islemleri` | [PermissionsController](../src/FurpaMerkezApi.WebApi/Controllers/PermissionsController.cs) | 4 | `/api/kullanici-islemleri/yetkiler` |
| `kullanici-islemleri` | [RolesController](../src/FurpaMerkezApi.WebApi/Controllers/RolesController.cs) | 4 | `/api/kullanici-islemleri/roller` |
| `kullanici-islemleri` | [UsersController](../src/FurpaMerkezApi.WebApi/Controllers/UsersController.cs) | 6 | `/api/kullanici-islemleri/kullanicilar` |
| `legacy` | [LegacyEDespatchBridgeController](../src/FurpaMerkezApi.WebApi/Controllers/Legacy/LegacyEDespatchBridgeController.cs) | 6 | `/api/legacy/e-irsaliye/{documentKind}/{documentSerie}/{documentOrderNo}/pdf` |
| `mal-kabul-islemleri` | [DepoMalKabulleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/MalKabulIslemleri/DepoMalKabulleri/DepoMalKabulleriController.cs) | 11 | `/api/mal-kabul-islemleri/depo-mal-kabulleri` |
| `mal-kabul-islemleri` | [FirmaMalKabulleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/MalKabulIslemleri/FirmaMalKabulleri/FirmaMalKabulleriController.cs) | 9 | `/api/mal-kabul-islemleri/mal-kabuller/firma` |
| `mal-kabul-islemleri` | [MalKabulFarklariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/MalKabulIslemleri/MalKabulFarklari/MalKabulFarklariController.cs) | 5 | `/api/mal-kabul-islemleri/mal-kabul-farklari` |
| `mobile-sync` | [MobileSyncController](../src/FurpaMerkezApi.WebApi/Controllers/MobileSyncController.cs) | 5 | `/api/mobile-sync/cari-katalogu` |
| `muhasebe-islemleri` | [MuhasebeIzlemeMerkeziController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/MuhasebeIslemleri/MuhasebeIzlemeMerkezi/MuhasebeIzlemeMerkeziController.cs) | 10 | `/api/muhasebe-islemleri/izleme/gunluk-ozet` |
| `operasyon-islemleri` | [AxataDepoOperasyonlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OperasyonIslemleri/AxataDepoOperasyonlariController.cs) | 6 | `/api/operasyon-islemleri/axata-depo-operasyonlari/trace` |
| `operasyon-islemleri` | [BelgeAkisTakibiController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OperasyonIslemleri/BelgeAkisTakibiController.cs) | 3 | `/api/operasyon-islemleri/belge-akis-takibi` |
| `operasyon-islemleri` | [DepoOperasyonPaneliController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OperasyonIslemleri/DepoOperasyonPaneliController.cs) | 1 | `/api/operasyon-islemleri/depo-operasyon-paneli` |
| `operasyon-islemleri` | [FirmaEvrakTakibiController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OperasyonIslemleri/FirmaEvrakTakibiController.cs) | 1 | `/api/operasyon-islemleri/firma-evrak-takibi` |
| `operasyon-islemleri` | [UrunDagilimlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OperasyonIslemleri/UrunDagilimlariController.cs) | 10 | `/api/operasyon-islemleri/urun-dagilimlari` |
| `operations` | [OperationsController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OperasyonIslemleri/OperationsController.cs) | 12 | `/api/operations/promofile` |
| `ortak-islemler` | [DuyurularController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OrtakIslemler/Duyurular/DuyurularController.cs) | 7 | `/api/ortak-islemler/duyurular` |
| `ortak-islemler` | [HomeSikayetOneriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OrtakIslemler/SikayetOneri/SikayetOneriController.cs) | 3 | `/api/ortak-islemler/sikayet-oneri` |
| `ortak-islemler` | [YonetimSikayetOneriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OrtakIslemler/SikayetOneri/SikayetOneriController.cs) | 4 | `/api/ortak-islemler/sikayet-oneri` |
| `permissions` | [PermissionsController](../src/FurpaMerkezApi.WebApi/Controllers/PermissionsController.cs) | 4 | `/api/permissions` |
| `rapor-islemleri` | [CiroHedefRaporlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/RaporIslemleri/CiroHedefRaporlari/CiroHedefRaporlariController.cs) | 2 | `/api/rapor-islemleri/ciro-hedef/karsilastirma` |
| `rapor-islemleri` | [KasaRaporlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/RaporIslemleri/KasaRaporlari/KasaRaporlariController.cs) | 2 | `/api/rapor-islemleri/kasa-raporlari/gider-pusulalari` |
| `rapor-islemleri` | [MalKabulRaporlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/RaporIslemleri/MalKabulRaporlari/MalKabulRaporlariController.cs) | 3 | `/api/rapor-islemleri/mal-kabul/tembel-subeler` |
| `rapor-islemleri` | [PromosyonRaporlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/RaporIslemleri/PromosyonRaporlari/PromosyonRaporlariController.cs) | 6 | `/api/rapor-islemleri/promosyon-raporlari/bultenler` |
| `rapor-islemleri` | [SatisAnalizleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/RaporIslemleri/SatisAnalizleri/SatisAnalizleriController.cs) | 27 | `/api/rapor-islemleri/satis-analizleri/eksik-cirolar` |
| `rapor-islemleri` | [StokRaporlariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/RaporIslemleri/StokRaporlari/StokRaporlariController.cs) | 27 | `/api/rapor-islemleri/stok-raporlari/karlilik` |
| `rapor-islemleri` | [TedarikciPerformansKarnesiController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/RaporIslemleri/TedarikciPerformansKarnesi/TedarikciPerformansKarnesiController.cs) | 2 | `/api/rapor-islemleri/tedarikci-performans-karnesi` |
| `roles` | [RolesController](../src/FurpaMerkezApi.WebApi/Controllers/RolesController.cs) | 4 | `/api/roles` |
| `sevk-islemleri` | [DepolarArasiSevklerController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/SevkIslemleri/DepolarArasiSevkler/DepolarArasiSevklerController.cs) | 21 | `/api/sevk-islemleri/depolar-arasi-sevkler` |
| `sevk-islemleri` | [FirmaSevkleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/SevkIslemleri/FirmaSevkleri/FirmaSevkleriController.cs) | 17 | `/api/sevk-islemleri/firma-sevkleri` |
| `siparis-islemleri` | [AlinanDepoSiparisleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/SiparisIslemleri/AlinanDepoSiparisleri/AlinanDepoSiparisleriController.cs) | 7 | `/api/siparis-islemleri/alinan-depo-siparisleri` |
| `siparis-islemleri` | [AlinanFirmaSiparisleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/SiparisIslemleri/AlinanFirmaSiparisleri/AlinanFirmaSiparisleriController.cs) | 5 | `/api/siparis-islemleri/alinan-firma-siparisleri` |
| `siparis-islemleri` | [OnerilenDepoSiparisleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/SiparisIslemleri/OnerilenDepoSiparisleri/OnerilenDepoSiparisleriController.cs) | 6 | `/api/siparis-islemleri/onerilen-depo-siparisleri` |
| `siparis-islemleri` | [OnerilenFirmaSiparisleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/SiparisIslemleri/OnerilenFirmaSiparisleri/OnerilenFirmaSiparisleriController.cs) | 3 | `/api/siparis-islemleri/onerilen-firma-siparisleri` |
| `siparis-islemleri` | [VerilenDepoSiparisleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/SiparisIslemleri/VerilenDepoSiparisleri/VerilenDepoSiparisleriController.cs) | 6 | `/api/siparis-islemleri/verilen-depo-siparisleri` |
| `siparis-islemleri` | [VerilenFirmaSiparisleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/SiparisIslemleri/VerilenFirmaSiparisleri/VerilenFirmaSiparisleriController.cs) | 9 | `/api/siparis-islemleri/verilen-firma-siparisleri` |
| `stok-islemleri` | [EtParcalamaController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/StokIslemleri/EtParcalama/EtParcalamaController.cs) | 7 | `/api/stok-islemleri/et-parcalama` |
| `stok-islemleri` | [MasrafFisleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/StokIslemleri/MasrafFisleri/MasrafFisleriController.cs) | 5 | `/api/stok-islemleri/masraf-fisleri` |
| `stok-islemleri` | [SayimSonuclariController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/StokIslemleri/SayimSonuclari/SayimSonuclariController.cs) | 5 | `/api/stok-islemleri/sayim-sonuclari` |
| `stok-islemleri` | [SktRafKontroluController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/StokIslemleri/SktRafKontrolu/SktRafKontroluController.cs) | 7 | `/api/stok-islemleri/skt-raf-kontrolu` |
| `stok-islemleri` | [StokAnomaliMerkeziController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/StokIslemleri/StokAnomaliMerkezi/StokAnomaliMerkeziController.cs) | 5 | `/api/stok-islemleri/stok-anomali-merkezi` |
| `stok-islemleri` | [VirmanlarController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/StokIslemleri/Virmanlar/VirmanlarController.cs) | 6 | `/api/stok-islemleri/virmanlar` |
| `stok-islemleri` | [ZayiatFisleriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/StokIslemleri/ZayiatFisleri/ZayiatFisleriController.cs) | 5 | `/api/stok-islemleri/zayiat-fisleri` |
| `terminal-installations` | [TerminalInstallationsController](../src/FurpaMerkezApi.WebApi/Controllers/TerminalInstallationsController.cs) | 1 | `/api/terminal-installations/heartbeat` |
| `users` | [UsersController](../src/FurpaMerkezApi.WebApi/Controllers/UsersController.cs) | 6 | `/api/users` |
| `yonetim` | [DuyurularController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OrtakIslemler/Duyurular/DuyurularController.cs) | 7 | `/api/yonetim/duyurular` |
| `yonetim` | [HomeSikayetOneriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OrtakIslemler/SikayetOneri/SikayetOneriController.cs) | 3 | `/api/yonetim/sikayet-oneri` |
| `yonetim` | [YonetimSikayetOneriController](../src/FurpaMerkezApi.WebApi/Controllers/Modules/OrtakIslemler/SikayetOneri/SikayetOneriController.cs) | 4 | `/api/yonetim/sikayet-oneri` |
<!-- END AUTO-GENERATED MODULES -->
