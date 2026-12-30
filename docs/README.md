# Furpa Merkez • Doküman haritası

[İlk kurulum ve test](../README.md) · [Modülü kodda bul](MODUL_REHBERI.md) · [İndeks ara](MIKRO_SORGU_VE_INDEX_ENVANTERI.md) · [Canlı sorununu incele](OPERASYON_HIZLI_MUDAHALE.md)

## Projeyi devralan kişi için ilk gün

| Sıra | Yapılacak iş | Beklenen sonuç |
|---|---|---|
| 1 | [Genel işleyiş](PROJE_GENEL_ISLEYISI.md) ve [ortam ayarlarını](PRODUCTION_HAZIRLIK.md) okuyun. | Bir işlem için Auth, Mikro, Furpa, Shopigo ve AXATA bağlantılarından hangilerinin kullanıldığını söyleyebilin. |
| 2 | [Modül rehberindeki](MODUL_REHBERI.md) şube listesi örneğini izleyin. | Ekran → HTTP yolu → yetki → servis → sorgu → test zincirini bulun. |
| 3 | [Kayıt kuralları](CREATE_EKRANLARI_IS_KURALLARI_OZETI.md) ile [güvenli tekrar](TERMINAL_GUVENLI_CREATE_AKISI.md) adımlarını okuyun. | Bağlantısı kopan işlemin sonucunu yeni kayıt açmadan araştırabilin. |
| 4 | [Geliştirici rehberi](GELISTIRICI_DEVAM_REHBERI.md) ile sözleşme testini çalıştırın. | Değişiklik olmadan doğrulama geçsin. Eski bir belge varsa hangi kaynaktan üretildiğini bilin. |
| 5 | [Yayın kontrolü](CANLIYA_GECIS_KONTROL_LISTESI.md) ve [geri dönüş](VERITABANI_YEDEK_ALMA_VE_GERI_DONUS_REHBERI.md) planını sorumlu kişiyle gözden geçirin. | Etkin sürümleri, izleme adresini, yedek konumunu ve yetkili kişiyi belirleyin. Gizli değerleri devir notuna koymayın. |

## Hangi kaynak neyi doğrular?

- **Rota ve alanlar** • [OpenAPI JSON](API_SOZLESMESI.json), [HTTP ve model referansı](API_SOZLESME_REFERANSI.md), [Angular ve terminal davranışları](UI_API_DOKUMANI.md). Sözleşme controller bilgisini taşır. Koşullu yetki, depo, durum ve tekrar kontrolleri için ilgili kod ve testleri de okuyun.
- **Veritabanı** • [Tek indeks envanteri](MIKRO_SORGU_VE_INDEX_ENVANTERI.md) kodun beklediği yapıyı ve salt okunur kontrolü gösterir. [Plan ve süre](SQL_PERFORMANS_TESPIT_SORGULARI.md) ile [stok yazma kilitleri](MIKRO_STOK_HAREKETLERI_KILIT_ANALIZI.md) ayrı incelenir. Tarihli ölçümler güncel sunucu durumu sayılmaz.
- **İşletim** • [Loglar ve disk kullanımı](LOG_VE_PERFORMANS_IYILESTIRMELERI.md), [izleme ekranı](VERITABANI_IZLEME_VE_WORKER_SAGLIGI.md), [worker görevleri ve müdahale](WORKER_YONETIM_VE_MUDAHALE_REHBERI.md), [çalışma anındaki ayarlar](API_RUNTIME_AYAR_YONETIMI.md).
- **Erişim ve kayıt** • [Menü ve yetki tanımları](YENI_MENU_YETKI_MIGRATION_REHBERI.md), [kayıt ve yetki kontrolleri](API_KAYIT_VE_YETKI_SAGLAMLASTIRMA.md), [evrak tarihi toleransı](EVRAK_TARIH_TOLERANSI.md), [terminal cihazları](TERMINAL_CIHAZ_IZLEME.md).

## Modüller ve iş akışları

| Alan | Rehberler |
|---|---|
| Ana sayfa, operasyon, dağıtım | [Kartların veri kaynakları](DEPO_OPERASYON_PANELI_VERI_KAYNAKLARI.md) · [Operasyon API'leri](OPERASYON_ISLEMLERI_DETAYLI_API_DOKUMANI.md) · [Ürün dağılımları](URUN_DAGILIMLARI_MANTIGI.md) |
| Sipariş ve AXATA | [Depo önerisi](DEPO_ONERILEN_SIPARIS.md) · [Firma önerisi](FIRMA_ONERILEN_SIPARIS.md) · [AXATA altyapısı](AXATA_ENTEGRASYON_ALTYAPISI.md) · [Görev kodları](AXATA_WORKER_GOREVLERI.md) |
| Sevk ve mal kabul | [Depo kabulü](DEPO_MAL_KABUL_ISLEYIS.md) · [Barkod ve fark iadesi](DEPO_MAL_KABUL_BARKOD_VE_FARK_IADESI.md) · [Firma kabulü](FIRMA_MAL_KABUL_SENARYO.md) |
| Ürün ve stok | [Barkod](BARKOD_COZUMLEME_VE_ARAMA_REHBERI.md) · [SKT](SKT_RAF_KONTROLU.md) · [Et parçalama](ET_PARCALAMA_MALIYET_VE_TEKRAR_DENEME.md) · [Anomaliler](STOK_ANOMALI_MERKEZI.md) · [Fiyat değişiklikleri](MIKRO_FIYAT_DEGISIKLIKLERI.md) |
| Raporlar | [Stok ve dönem karşılaştırma](STOK_RAPORLARI_KONTROL_VE_DONEM_KARSILASTIRMA.md) · [Stok hareket özeti SQL örnekleri](STOK_HAREKETLERI_OZET_SQL_ORNEKLERI.md) |
| Kasa ve tahsilat | [Yeni kasa analizi](YENI_KASA_ANALIZLERI.md) · [Shopigo promosyon](SHOPIGO_PROMOSYON_YONETIMI.md) · [POS ve banka](KASA_POS_BANKA_ICMAL_VERI_AKISI.md) · [İcmal ve Z raporu](KASA_SAYIMI_ICMAL_YETKI_Z_RAPORU_REHBERI.md) |
| Muhasebe | [Kasa hareketi aktarımı](KASA_HAREKET_AKTARIMI_MUHASEBE_AKISI.md) · [Mikro muhasebe](MIKRO_MUHASEBE_AKIS_REHBERI.md) · [KDV](MIKRO_KDV_VERGI_KURALI.md) · [İzleme](MUHASEBE_IZLEME_MERKEZI.md) |
| Fatura ve e-irsaliye | [Servis, çıktı ve alternatif görünüm](E_FATURA_E_IRSALIYE_SERVIS_DOKUMANI.md) · [Gönderim](FATURA_GONDERIM_SISTEMI.md) · [UBL](UBL_FATURA_MANTIGI.md) |
| Manav, künye ve çevrim içi satış | [Manav paneli](MANAV_OPERASYON_PANELI.md) · [Kabul ve etiket](MANAV_MAL_KABUL_VE_ETIKET_API.md) · [Kasa sipariş ve sevk](MANAV_KASA_SIPARIS_SEVK_AKISI.md) · [HKS](HKS_ENTEGRASYONU.md) · [Trendyol Go](TRENDYOL_GO_ENTEGRASYONU.md) |

## Belgelerin bakımını yapmak

[Üretim ve doğrulama adımları](GELISTIRICI_DEVAM_REHBERI.md) sözleşme testiyle başlar. Yeni rehberi bu sayfaya ekleyin. [İstemci kopyalarını kontrol eden betik](../tools/Sync-ClientDocs.ps1) her iki projedeki izlenen ortak dosyaları karşılaştırır. Projeye özel README dosyaları bağımsızdır.

## SQL dosyalarının kullanım amacı

Dosyalar toplu çalıştırılacak bir yayın paketi oluşturmaz. Hedefi ve mevcut şemayı doğrulayın.

| Amaç | Dosyalar |
|---|---|
| Ana indeks kataloğu ve isteğe bağlı performans | [Ana SQL](UYGULAMA_INDEXLERI.sql) · [Furpa POS karşılaştırma](KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql) |
| Özelliğe bağlı şema | [Furpa etiket](ETIKET_BELGESI_TEKRAR_KORUMASI.sql) · [Mikro icmal](ICMAL_RAPOR_NO_GECIS.sql) · [AuthDb terminal depolama](TERMINAL_DEPOLAMA_AUTHDB.sql) · [AuthDb cihaz tanısı](TERMINAL_TANI_AUTHDB.sql) |
| Tanı | [Trendyol kuyruk boyutu](TRENDYOL_GO_KUYRUK_BOYUTU.sql) |

## Geçiş, tasarım ve geçmiş incelemeler

Bu kaynaklar kararların nedenini açıklar. Canlı kurulum ve güncel uçlar için üstteki sözleşmeyi, etkin ayarları ve migration geçmişini esas alın.

- [Mikro Desktop geçişi](MIKRO_DESKTOP_GECIS_REHBERI.md) · [REST analizi](MIKRO_REST_API_GECIS_ANALIZI.md) · [Prosedür incelemesi](MIKRO_PROSEDUR_ANALIZI.md) · [Postman rehberi](MIKRO_API_POSTMAN_DOKUMANI.md)
- [18 Aralık yayın kayıtları](YAYIN_NOTLARI_2026_12_18.md)
- [AuthDb bağımlılık planı](AUTH_DB_TABLO_ONCELIKLERI_VE_MIKRO_BAGIMSIZLIK_PLANI.md) · [Eski WinForms rapor envanteri](rapor-modulu-envanter.md)
