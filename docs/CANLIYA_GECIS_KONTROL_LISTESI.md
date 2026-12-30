# Canlıya geçiş kontrol listesi

Bu sayfa her yayın için tekrar kullanılır. Önceki geçişlere ait kanıtlar [tarihli kayıtta](YAYIN_NOTLARI_2026_12_18.md) bulunur. Eski test ve migration sonuçları hedef sunucunun durumunu göstermez.

## 1. Yayın kararını kayda alın

| Bilgi | Doldurulacak değer |
|---|---|
| Sürüm | API, Angular, terminal commit veya paket sürümü, önceki sürümler |
| Etki | Değişen modül, kullanıcı grubu, yetki, dış servis ve şema |
| Hedef | Ortam, site, etkin veritabanları ve sorumlu kişi |
| Dönüş | Önceki paket konumu, yedek, durdurma ölçütü ve karar sorumlusu |
| Sonuç | Test tarihi, örnek depo, beklenen/gerçek sonuç ve varsa destek kodu |

## 2. Yayından önce

- [ ] [Production ayarlarını](PRODUCTION_HAZIRLIK.md) hedefteki etkin değerlerle karşılaştırın. Özellikle Mikro okuma ve yazma veritabanları, AuthDb, dış servis adresleri, worker modu ve erişim kapsamını kontrol edin.
- [ ] [Doğrulama betiğini](../tools/verify.ps1) çalıştırın. SQL Server gerektiren atlanmış senaryoları ayrıca kaydedin. Değişen istemcinin testlerini ve dağıtılacak yapılandırmayla derlemesini doğrulayın.
- [ ] [Sözleşme ve istemci kopyalarını](GELISTIRICI_DEVAM_REHBERI.md) denetleyin. Yeni zorunlu alan varsa eski terminaller ve bekleyen çevrimdışı istekler için geçiş planı hazırlayın.
- [ ] Gerekli dosya ve veritabanı yedeklerinin yerini, erişimini ve geri yükleme yöntemini doğrulayın. [SQL Server yedek rehberi](VERITABANI_YEDEK_ALMA_VE_GERI_DONUS_REHBERI.md).
- [ ] Aktif işlemleri ve [worker kuyruklarını](WORKER_YONETIM_VE_MUDAHALE_REHBERI.md) inceleyin. Eski ve yeni sürümün aynı dış aktarımı eşzamanlı başlatmasını önleyin. Devam eden yazma işlemlerinin sonucunu netleştirin.

## 3. Şema ve yayın sırası

| Değişiklik | Neyi doğrulamalı? |
|---|---|
| AuthDb | [Migration dosyaları](../src/FurpaMerkezApi.Infrastructure/Migrations) ile hedefteki `__EFMigrationsHistory` kayıtlarını karşılaştırın. Production dosyasında açılış migration'ı kapalıdır. EF model farkı testi hedefte hangi migration'ın uygulandığını söylemez. |
| Terminal cihaz ölçümleri | [Depolama](TERMINAL_DEPOLAMA_AUTHDB.sql) ve [cihaz tanısı](TERMINAL_TANI_AUTHDB.sql) geçişlerinin kapsamını kontrol edin. EF ile tamamlanan geçişi ayrıca elle uygulamayın. |
| Etiket gönderim kimliği | Furpa `LabelDocuments` üzerinde kolonlar ve filtreli benzersiz indeks. [Kontrol ve kurulum](ETIKET_BELGESI_TEKRAR_KORUMASI.sql). |
| İcmal rapor numarası | Mikro iş veritabanındaki `Summaries.ReportNo` alanı `nvarchar(40) NULL`. [Geçiş](ICMAL_RAPOR_NO_GECIS.sql). |
| Performans | [İndeks envanterinde](MIKRO_SORGU_VE_INDEX_ENVANTERI.md) ilgili tablo ve anahtarı arayın. Yalnız ölçümle gerekçelendirilmiş kurulumları ayrı planlayın. |

Hedef AuthDb'de geçmişi salt okunur inceleyin. Özel geçmiş tablosu kullanan kurulumlarda adını uyarlayın.

```sql
SELECT DB_NAME() AS database_name, MigrationId, ProductVersion
FROM dbo.__EFMigrationsHistory
ORDER BY MigrationId DESC;
```

1. Gereken ve önceki sürümle uyumlu şemayı hazırlayın. Uyumsuz değişikliklerde yazma trafiğini durdurma ve geri alma planını önceden belirleyin.
2. API'yi yayınlayın. Sürümü ve hazır olma durumunu kontrol edin. Yeni yetki varsa katalog, rol ve oturum yenilenmesini doğrulayın.
3. API ile uyumlu Angular paketini, ardından gerekiyorsa terminali pilot gruba dağıtın. Yeni sürüm almamış bir terminali de sınayın.

## 4. Yayın sonrası kısa kontrol

| Kontrol | Beklenen sonuç |
|---|---|
| `GET /health/live` ve `GET /health/ready` | Süreç yanıt verir. Hazır olma sonucunda bağımlılık, yazılabilir klasör ve worker sorunları incelenir. |
| Tek depo / tüm depolar | Yetkili kullanıcı kendi kapsamındaki kayıtları görür. Yetkisiz yönetim ve başka depoya yazma engellenir. |
| Liste → detay | Aynı belge kimliği, tarih, satır ve miktar. Depo öncelikleri kartıyla açılan liste aynı filtrede olmalı. |
| Log ve dış sistemler | Yeni hata, uzayan kuyruk, tekrarlanan aktarım veya disk uyarısı var mı? Örnek isteği `X-Correlation-Id` ile takip edin. |
| Kayıt ve tekrar | İzole ortamda aynı kimlikle tekrar, zaman aşımı, çift tıklama ve eski istemciyi deneyin. Canlı satış, bildirim, sevk ya da fatura üretmeden durumu inceleyin. |

## 5. Yayını durdurma ve geri dönüş

Yanlış depo erişimi, mükerrer kayıt, kayıp satır veya kalıcı bağımlılık hatasında yayılımı durdurun. Zamanı, evrakı, istek kimliğini, son başarılı adımı ve sürümü kaydedin. Sorunlu işin yeni gönderimlerini durdurup hedef sistemdeki sonucu doğrulayın.

Önceki paket mevcut şema ve yeni durum kodlarını okuyabiliyorsa geri alın. Şema geri dönüşü ayrı karardır. Yedekten dönmeden önce yedek sonrasındaki işlemleri ve dış sistemlere ulaşan belgeleri karşılaştırın. Yeniden açmadan önce sağlık, yetki, örnek belge ve kuyruk kontrollerini tekrarlayın.
