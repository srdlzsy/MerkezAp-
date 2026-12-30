# Mikro sorguları ve uygulama indeksleri

[Doküman haritası](README.md) · [Kurulum dosyalarındaki indeksler](#sql-dosyalarındaki-indeksler) · [Sorgu tanısı](SQL_PERFORMANS_TESPIT_SORGULARI.md) · [Yazma kilitleri](MIKRO_STOK_HAREKETLERI_KILIT_ANALIZI.md)

## Bir indeks arıyorsanız

Bu sayfada tablo veya indeks adını arayın. **SQL dosyalarındaki indeksler** ve **AuthDbContext modelindeki indeksler** bölümleri sözleşme testiyle üretilir. SQL satırına tıklayarak anahtar sırasını, filtreyi, INCLUDE alanlarını ve varsa yükseltme koşulunu görün. Alt bölümlerdeki tarihli sayılar eski ölçümlerdir. Bir indeksin hedef sunucuda mevcut ve etkin olduğunu aşağıdaki sorguyla doğrulayın.

| Kaynak | Kapsam | Uygulama kararı |
|---|---|---|
| [UYGULAMA_INDEXLERI.sql](UYGULAMA_INDEXLERI.sql) | Mikro hareket, sipariş ve fiyat sorguları, Furpa yardımcı tabloları, AuthDb e-irsaliye ve Trendyol kuyrukları | Ana kurulum dosyası. Birden fazla `USE` içerir. Hedef veritabanlarını, tabloyu ve seçtiğiniz bloğun ön koşullarını doğrulayın. |
| [KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql](KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql) | Furpa POS satış, satır ve ödeme tabloları | İsteğe bağlı performans çalışması. Aynı dönem ve şubede plan ile okumaları önce ve sonra karşılaştırın. |
| [ETIKET_BELGESI_TEKRAR_KORUMASI.sql](ETIKET_BELGESI_TEKRAR_KORUMASI.sql) | Furpa `LabelDocuments` kolonları ve filtreli benzersiz indeks | Gönderim kimliğinin tekilliği kayıt güvenliğinin parçasıdır. Tek ürünün iki satırda bulunmasını engellemez. |
| [AuthDb migration geçmişi](../src/FurpaMerkezApi.Infrastructure/Migrations) | EF tarafından yönetilen tablolar ve indeksler | Önce hedefte `__EFMigrationsHistory` kontrol edilir. Yeni ve eski ortam farkını bir migration planıyla kapatın. |

**Aynı tablo adı farklı veritabanlarında olabilir.** Ana dosyada `Summaries`, `BanknoteMovements` ve `GiftCheckMovements` için Furpa hedeflenir. [İcmal kaydı](../src/FurpaMerkezApi.Infrastructure/Modules/KasaIslemleri/KasaSayimlari/Commands/CashSummaryCommandsUseCase.cs) ise bu tabloları `MikroWriteDbContext` üzerinden yazar. Birinde kurulu indeks diğerindeki işlemi hızlandırmaz. Önce gerçek bağlantı, SQL ve plandaki tabloyu tespit edin.

### Depo önceliklerinde yavaşlık ve kilit beklemesi

Ana sayfa ile depo operasyon paneli aynı sorguyu kullanır. İki saniyeyi aşan başarılı okumalar için `Slow warehouse snapshot` kaydını arayın. `TotalMs` yeniden denemeleri de kapsar. `Attempts` sorgu grubunun kaç kez çalıştırıldığını, `ShipmentMs` ve `CompanyMs` son başarılı denemedeki sevk ve firma sorgularının sürelerini gösterir.

`IX_FR_STH_DepoOncelik_Tarih` isteğe bağlıdır. Kurulum dosyasında `@DepoOncelikTarihIndeksi = 0` ile kapalı gelir. Sevk sorgusunda tarih aralığına göre çok sayıda satır okunuyorsa önce test ortamında aynı tarih aralığının gerçek planını, mantıksal okumalarını ve süresini karşılaştırın. İndeksin disk alanını ve sevk yazma süresine etkisini de ölçün. Uygulama kararı verilirse hedef Mikro veritabanını ve çevrimiçi indeks desteğini doğrulayıp yalnız ilgili bloğu gerekli SET ayarlarıyla bakım penceresinde çalıştırın.

`IX_FR_CHA_GelenFatura_Tarih` gelen fatura listesindeki Mikro kontrolünü destekler. Anahtar `cha_tarihi`, kapsam evrak tipi 0 ve 61 olan tarihli hareketlerdir. İptal alanı boş olan hareketler sorgudaki mevcut kurala göre geçerlidir. UUID, belge numarası ve evrak sırası eşleşmeleri ile VKN kontrolü korunur. Tarih aralığı değiştikçe SQL Server sorgu planını yeniden oluşturur.

Kurulum için `UYGULAMA_INDEXLERI.sql` içindeki `@GelenFaturaTarihIndeksi` bloğu varsayılan olarak kapalıdır. Çevrimiçi indeks desteğini, boş alanı ve hedef veritabanını doğruladıktan sonra yalnız bu bloğu gerekli SET ayarları ile 1 yaparak çalıştırın. Aynı adla indeks varsa betik yeniden oluşturmaz. Ölçümde aynı tarihler ve anahtarlarla önce sonuçları, ardından mantıksal okumaları karşılaştırın. Liste süresinde AuthDb ve Mikro adımlarını ayrı değerlendirin.

### Salt okunur kontrol

SSMS'de **inceleyeceğiniz veritabanına** bağlanın. Sadece tablo adını değiştirin. Boş sonuçta önce veritabanı, şema, tablo ismi ve metadata okuma yetkisini kontrol edin.

```sql
DECLARE @Table nvarchar(257) = N'dbo.STOK_HAREKETLERI';

SELECT DB_NAME() AS database_name, OBJECT_SCHEMA_NAME(i.object_id) AS schema_name,
       OBJECT_NAME(i.object_id) AS table_name, i.name, i.is_disabled, i.is_unique,
       i.filter_definition, ic.key_ordinal, c.name AS column_name,
       ic.is_descending_key, ic.is_included_column
FROM sys.indexes AS i
JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
WHERE i.object_id = OBJECT_ID(@Table, N'U') AND i.index_id > 0
ORDER BY i.name, ic.is_included_column, ic.key_ordinal, ic.index_column_id;
```

### Hangi sorguda nereden başlamalı?

| Belirti | İlk kontrol |
|---|---|
| E-irsaliye numarası alınırken bekleme | [Numara sorgusu](../src/FurpaMerkezApi.Infrastructure/Services/EDespatchNumberQuery.cs) belge numarası üzerinde FRM + yıl aralığını ve uzunluğu kontrol eder. Belge tarihiyle kısıtlamayın. Planda `sth_belge_no` erişimini kontrol edin. |
| Trendyol paketleri bekliyor | `IX_FR_TG_BatchDue` yalnız bekleyen ve işlenen görevleri kapsar. Worker her turda bir kez en fazla 20 aday okur. Planda görev seçimi için ana tabloya dönüş olup olmadığını, kilit kayıtlarında da okuma ve güncellemeyi karşılaştırın. Boş kuyrukta sıfır okuma normaldir. |
| Barkod çözümlemede `stock-seed` yavaş | Önce stok kodu, tam eşleşme yoksa dolu GTIN değerleri aranır. İkinci sorgunun planında `IX_FR_STOKLAR_Gtin` kullanımını ve varsa Mikro kilitlerini kontrol edin. `BARKOD_TANIMLARI` sorgusu ayrıdır. |
| Ürün aramada yüksek okuma | Birim bilgisi doğrudan stok kartının fiyat birimine karşılık gelen dört alandan alınır. Kaynak depo filtresi okuyucuda çalışıyorsa sonuç sınırı filtre sonrasında uygulanır. |
| Tek etiket yavaş | [Ürün sorgusu](../src/FurpaMerkezApi.Infrastructure/Modules/KasaIslemleri/EtiketBelgeleri/LabelProductQueryExecutor.cs) stok başına satış fiyatı ve fiyat geçmişinden birer kayıt seçer. Planda `sfiyat_stokkod` ve `fid_stok_kod` filtrelerini, `TOP (1)` ve sıralama maliyetini kontrol edin. Son gelen ürün listesi farklı bir sorgudur. |
| Gelen faturada Mikro durumu yavaş | [Eşleştirme](../src/FurpaMerkezApi.Infrastructure/Modules/FaturaIslemleri/FaturaGoruntuleme/InvoiceViewingQueryExecutor.cs) tarih, UUID, belge ve sıra adaylarını kullanır. Aynı anda gelen eşdeğer okumalar paylaşılır. Farklı isteklerde kalıcı sonuç önbelleği yoktur. Birden çok adayda tutarın çoğalmadığını da sınayın. |
| Sevk veya kabul kaydı uzun sürüyor | Kilit beklemesini sorgu süresinden ayırın. Kaydetme sonrası iz sorgusu ile liste sorgusu farklı anahtarlara gider. [Kilit analizi](MIKRO_STOK_HAREKETLERI_KILIT_ANALIZI.md) |
| AXATA siparişi eksik görünüyor | Önce kaynak ve hedef satırlarını karşılaştırın. Aktarımın bütünlüğünü belirleyen okumalar için kirli okuma kullanmayın. [AXATA görevleri](AXATA_WORKER_GOREVLERI.md) |

### Değişiklik öncesi ve sonrası

1. Sorgu adı, tarih/depo parametreleri, örnek evrak, satır sayısı, süre, mantıksal okuma ve beklemeyi kaydedin. Büyük tabloda aynı anahtarın farklı isimli karşılığını da arayın.
2. Mevcut indeksin kapsamını ve yazma maliyetini inceleyin. Kurulumdan önce DDL'yi, kesinti planını, boş alanı, log alanını ve SQL Server'ın desteklediği seçenekleri kontrol edin. Ana dosya bazı firma indekslerinde `DROP_EXISTING` kullanır. Her blok için aynı çevrim içi çalışma garantisi yoktur.
3. Yetkili bakım penceresinde sadece ilgili bloğu kendi `USE`, `SET` ve ön koşullarıyla değerlendirin. Dosyanın sonundaki rapor ad kalıplarına göre süzer. Eksik indeksi raporda satır olarak göremezsiniz. Yukarıdaki sorguyla hedefte ayrıca kontrol edin.
4. Aynı sorgu ve parametrelerde sonuçları ve planı karşılaştırın. Etkiyi yoğun saatte tekrar ölçün. Düşük kullanım sayacı tek başına kaldırma gerekçesi değildir. Tekillik ve kayıt koruması sağlayan indeksleri performans gerekçesiyle kaldırmayın.

<!-- BEGIN AUTO-GENERATED INDEXES -->
## SQL dosyalarındaki indeksler

Bağlantı doğrudan tanıma gider. Tekrarlanan kurulum ve yükseltme blokları aynı satırda gösterilir. Filtre ve INCLUDE ayrıntılarını bağlantıdan kontrol edin.

### [ETIKET_BELGESI_TEKRAR_KORUMASI.sql](ETIKET_BELGESI_TEKRAR_KORUMASI.sql) · 1 indeks

| Veritabanı / tablo | İndeks | Sıralı anahtar | Benzersiz | SQL satırı |
|---|---|---|---|---|
| `Furpa.LabelDocuments` | `UX_LabelDocuments_ClientRequestId` | `ClientRequestId` | Evet | [22](ETIKET_BELGESI_TEKRAR_KORUMASI.sql#L22) |

### [KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql](KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql) · 3 indeks

| Veritabanı / tablo | İndeks | Sıralı anahtar | Benzersiz | SQL satırı |
|---|---|---|---|---|
| `Furpa.PosFaturaSatirs` | `IX_Furpa_PosFaturaSatirs_Tarih_Sube_FaturaGuid` | `Tarih, Sube, FaturaGuid` | Hayır | [10](KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql#L10) |
| `Furpa.PosFaturaOdemes` | `IX_Furpa_PosFaturaOdemes_Tarih_Sube` | `Tarih, Sube` | Hayır | [16](KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql#L16) |
| `Furpa.PosFaturas` | `IX_Furpa_PosFaturas_Tarih_Sube` | `Tarih, Sube` | Hayır | [22](KASA_SATIS_KARSILASTIRMA_INDEKSLERI.sql#L22) |

### [UYGULAMA_INDEXLERI.sql](UYGULAMA_INDEXLERI.sql) · 33 indeks

| Veritabanı / tablo | İndeks | Sıralı anahtar | Benzersiz | SQL satırı |
|---|---|---|---|---|
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_EtiketSonGelen` | `sth_giris_depo_no, sth_stok_kod` | Hayır | [68](UYGULAMA_INDEXLERI.sql#L68) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_FirmaMalKabul_Liste` | `sth_giris_depo_no, sth_tarih` | Hayır | [119](UYGULAMA_INDEXLERI.sql#L119), [561](UYGULAMA_INDEXLERI.sql#L561), [614](UYGULAMA_INDEXLERI.sql#L614) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_FirmaMalKabul_Trace` | `sth_eticaret_kanal_kodu, sth_satirno` | Hayır | [163](UYGULAMA_INDEXLERI.sql#L163) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_DepoIade_Trace` | `sth_eticaret_kanal_kodu, sth_cikis_depo_no, sth_tarih, sth_satirno` | Hayır | [200](UYGULAMA_INDEXLERI.sql#L200) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_DepoSevk_Trace` | `sth_eticaret_kanal_kodu, sth_cikis_depo_no, sth_tarih, sth_satirno` | Hayır | [231](UYGULAMA_INDEXLERI.sql#L231) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_DepoSevk_Duplicate` | `sth_cikis_depo_no, sth_nakliyedeposu, sth_giris_depo_no, sth_tarih, sth_belge_tarih, sth_evrakno_seri, sth_create_date, sth_evrakno_sira, sth_satirno` | Hayır | [270](UYGULAMA_INDEXLERI.sql#L270) |
| `MikroDesktop_FURPA_2024.DEPOLAR_ARASI_SIPARISLER` | `IX_FR_DAS_GirisTarih_Liste` | `ssip_girdepo, ssip_tarih` | Hayır | [312](UYGULAMA_INDEXLERI.sql#L312) |
| `MikroDesktop_FURPA_2024.DEPOLAR_ARASI_SIPARISLER` | `IX_FR_DAS_CikisTarih_Liste` | `ssip_cikdepo, ssip_tarih` | Hayır | [334](UYGULAMA_INDEXLERI.sql#L334) |
| `MikroDesktop_FURPA_2024.DEPOLAR_ARASI_SIPARISLER` | `IX_Furpa_SafeCreateTrace_WarehouseOrder` | `ssip_special1, ssip_special2, ssip_special3, ssip_girdepo, ssip_cikdepo` | Hayır | [356](UYGULAMA_INDEXLERI.sql#L356) |
| `MikroDesktop_FURPA_2024.SIPARISLER` | `IX_Furpa_SafeCreateTrace_CompanyOrder` | `sip_tip, sip_cins, sip_eticaret_kanal_kodu, sip_depono, sip_musteri_kod` | Hayır | [372](UYGULAMA_INDEXLERI.sql#L372) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_AXATA_G01_SipUid` | `sth_sip_uid` | Hayır | [389](UYGULAMA_INDEXLERI.sql#L389) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI_EK` | `IX_FR_STHEK_SubeSipUid` | `sth_subesip_uid` | Hayır | [403](UYGULAMA_INDEXLERI.sql#L403) |
| `MikroDesktop_FURPA_2024.STOK_FIYAT_DEGISIKLIKLERI` | `IX_FR_FID_EtiketFiyatDegisikligi` | `fid_depo_no, fid_lastup_date DESC, fid_stok_kod` | Hayır | [413](UYGULAMA_INDEXLERI.sql#L413) |
| `Furpa.Summaries` | `IX_FR_Summaries_DateBranch` | `SummaryDate, BranchNo` | Hayır | [435](UYGULAMA_INDEXLERI.sql#L435) |
| `Furpa.Summaries` | `IX_FR_Summaries_Document` | `BranchNo, DocumentSerie, DocumentOrderNo, PaymentTypeID` | Hayır | [454](UYGULAMA_INDEXLERI.sql#L454) |
| `Furpa.BanknoteMovements` | `IX_FR_BanknoteMovements_Document` | `BranchNo, DocumentSerie, DocumentOrderNo` | Hayır | [475](UYGULAMA_INDEXLERI.sql#L475) |
| `Furpa.GiftCheckMovements` | `IX_FR_GiftCheckMovements_Document` | `BranchNo, DocumentSerie, DocumentOrderNo` | Hayır | [484](UYGULAMA_INDEXLERI.sql#L484) |
| `Furpa.CashRegisterDetails` | `IX_CashRegisterDetails_CashNo_PaymentTypeNo` | `CashNo, PaymentTypeNo` | Hayır | [495](UYGULAMA_INDEXLERI.sql#L495) |
| `FurpaMerkezDb.edespatch_submissions` | `IX_edespatch_submissions_document_key` | `document_key` | Evet | [507](UYGULAMA_INDEXLERI.sql#L507) |
| `FurpaMerkezDb.edespatch_submissions` | `IX_edespatch_submissions_document_no` | `document_no` | Evet | [515](UYGULAMA_INDEXLERI.sql#L515) |
| `FurpaMerkezDb.edespatch_submissions` | `IX_edespatch_submissions_status_next_attempt_at_utc` | `status, next_attempt_at_utc` | Hayır | [523](UYGULAMA_INDEXLERI.sql#L523) |
| `FurpaMerkezDb.edespatch_submissions` | `IX_edespatch_submissions_uuid` | `uuid` | Evet | [531](UYGULAMA_INDEXLERI.sql#L531) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_FirmaCikis_Liste` | `sth_cikis_depo_no, sth_normal_iade, sth_belge_tarih` | Hayır | [658](UYGULAMA_INDEXLERI.sql#L658), [710](UYGULAMA_INDEXLERI.sql#L710) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_DepoSevkCikis_Liste` | `sth_cikis_depo_no, sth_normal_iade, sth_tarih` | Hayır | [753](UYGULAMA_INDEXLERI.sql#L753) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_DepoSevkNakliye_Liste` | `sth_nakliyedeposu, sth_tarih` | Hayır | [794](UYGULAMA_INDEXLERI.sql#L794) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_DepoSevkGiris_Liste` | `sth_giris_depo_no, sth_tarih` | Hayır | [835](UYGULAMA_INDEXLERI.sql#L835) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_StokFisi_Trace` | `sth_eticaret_kanal_kodu, sth_cikis_depo_no, sth_cins, sth_tarih, sth_satirno` | Hayır | [876](UYGULAMA_INDEXLERI.sql#L876) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_StokFisi_Liste` | `sth_cikis_depo_no, sth_cins, sth_belge_tarih` | Hayır | [918](UYGULAMA_INDEXLERI.sql#L918) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_Virman_Liste` | `sth_cikis_depo_no, sth_belge_tarih` | Hayır | [962](UYGULAMA_INDEXLERI.sql#L962) |
| `MikroDesktop_FURPA_2024.STOK_HAREKETLERI` | `IX_FR_STH_DepoOncelik_Tarih` | `sth_tarih` | Hayır | [1008](UYGULAMA_INDEXLERI.sql#L1008) |
| `MikroDesktop_FURPA_2024.CARI_HESAP_HAREKETLERI` | `IX_FR_CHA_GelenFatura_Tarih` | `cha_tarihi` | Hayır | [1033](UYGULAMA_INDEXLERI.sql#L1033) |
| `FurpaMerkezDb.trendyol_go_batch_follow_up_tasks` | `IX_FR_TG_BatchDue` | `next_attempt_at_utc, created_at_utc, Id` | Hayır | [1060](UYGULAMA_INDEXLERI.sql#L1060) |
| `MikroDesktop_FURPA_2024.STOKLAR` | `IX_FR_STOKLAR_Gtin` | `sto_kuresel_urun_numarasi` | Hayır | [1083](UYGULAMA_INDEXLERI.sql#L1083) |

## AuthDbContext modelindeki 105 indeks

EF modelinin hedefidir. Birincil anahtarlar ve canlıdaki ek indeksler dahil değildir. İki listede geçen e-irsaliye indekslerini iki kez saymayın.

| Tablo | İndeks | Sıralı anahtar | Benzersiz |
|---|---|---|---|
| `announcement_reads` | `ix_announcement_reads_user_read_at` | `user_id, read_at_utc` | Hayır |
| `announcement_targets` | `ix_announcement_targets_announcement_id` | `announcement_id` | Hayır |
| `announcement_targets` | `ix_announcement_targets_type_warehouse` | `type, warehouse_no` | Hayır |
| `announcement_targets` | `ix_announcement_targets_user_id` | `user_id` | Hayır |
| `announcements` | `IX_announcements_archived_by_user_id` | `archived_by_user_id` | Hayır |
| `announcements` | `ix_announcements_created_by_user_id` | `created_by_user_id` | Hayır |
| `announcements` | `ix_announcements_status_published_at` | `status, published_at_utc` | Hayır |
| `api_runtime_setting_audits` | `IX_api_runtime_setting_audits_section_changed` | `section_name, changed_at_utc` | Hayır |
| `api_runtime_settings` | `IX_api_runtime_settings_active_updated` | `is_active, updated_at_utc` | Hayır |
| `app_permissions` | `ux_app_permissions_code` | `code` | Evet |
| `app_refresh_tokens` | `ix_app_refresh_tokens_user_expires_at` | `user_id, expires_at_utc` | Hayır |
| `app_refresh_tokens` | `ux_app_refresh_tokens_token_hash` | `token_hash` | Evet |
| `app_role_permissions` | `IX_app_role_permissions_permission_id` | `permission_id` | Hayır |
| `app_roles` | `ux_app_roles_name` | `name` | Evet |
| `app_user_client_roles` | `ix_app_user_client_roles_role_id` | `role_id` | Hayır |
| `app_user_roles` | `IX_app_user_roles_role_id` | `role_id` | Hayır |
| `app_users` | `ux_app_users_normalized_email` | `normalized_email` | Evet |
| `app_users` | `ux_app_users_normalized_username` | `normalized_username` | Evet |
| `axata_synchronization_document_states` | `ix_axata_sync_document_state_next_attempt` | `task_code, next_attempt_at_utc` | Hayır |
| `axata_synchronization_document_states` | `ux_axata_sync_document_state_task_document` | `task_code, document_key` | Evet |
| `database_monitoring_incidents` | `ix_database_monitoring_incidents_active_last_seen` | `resolved_at_utc, last_seen_at_utc` | Hayır |
| `database_monitoring_incidents` | `ux_database_monitoring_incidents_fingerprint` | `fingerprint` | Evet |
| `database_session_termination_audits` | `IX_database_session_termination_audits_requested_by_user_id` | `requested_by_user_id` | Hayır |
| `database_session_termination_audits` | `ix_database_session_termination_audits_requested_at` | `requested_at_utc` | Hayır |
| `database_session_termination_audits` | `ix_database_session_termination_audits_session_requested` | `session_id, requested_at_utc` | Hayır |
| `despatch_drivers` | `IX_despatch_drivers_created_by_user_id` | `created_by_user_id` | Hayır |
| `despatch_drivers` | `IX_despatch_drivers_updated_by_user_id` | `updated_by_user_id` | Hayır |
| `despatch_drivers` | `ix_despatch_drivers_active_name` | `is_active, last_name, first_name` | Hayır |
| `despatch_drivers` | `ix_despatch_drivers_active_plate` | `is_active, plate_number` | Hayır |
| `document_flow_events` | `ix_document_flow_events_flow_occurred` | `document_flow_id, occurred_at_utc` | Hayır |
| `document_flow_events` | `ix_document_flow_events_successful_creation` | `document_flow_id` | Hayır |
| `document_flows` | `ix_document_flows_source_warehouse_updated` | `source_warehouse_no, updated_at_utc` | Hayır |
| `document_flows` | `ix_document_flows_status_updated` | `status, updated_at_utc` | Hayır |
| `document_flows` | `ix_document_flows_target_warehouse_updated` | `target_warehouse_no, updated_at_utc` | Hayır |
| `document_flows` | `ux_document_flows_flow_key` | `flow_key` | Evet |
| `edespatch_submissions` | `IX_edespatch_submissions_document_key` | `document_key` | Evet |
| `edespatch_submissions` | `IX_edespatch_submissions_document_no` | `document_no` | Evet |
| `edespatch_submissions` | `IX_edespatch_submissions_status_next_attempt_at_utc` | `status, next_attempt_at_utc` | Hayır |
| `edespatch_submissions` | `IX_edespatch_submissions_uuid` | `uuid` | Evet |
| `expiry_shelf_actions` | `IX_expiry_shelf_actions_expiry_shelf_batch_id` | `expiry_shelf_batch_id` | Hayır |
| `expiry_shelf_actions` | `ix_expiry_shelf_actions_check_performed` | `expiry_shelf_check_id, performed_at_utc` | Hayır |
| `expiry_shelf_batches` | `ix_expiry_shelf_batches_expiry_date` | `expiry_date` | Hayır |
| `expiry_shelf_batches` | `ux_expiry_shelf_batches_check_date` | `expiry_shelf_check_id, expiry_date` | Evet |
| `expiry_shelf_checks` | `ix_expiry_shelf_checks_warehouse_stock_checked` | `warehouse_no, stock_code, checked_at_utc` | Hayır |
| `expiry_shelf_checks` | `ux_expiry_shelf_checks_client_request_id` | `client_request_id` | Evet |
| `feedback_items` | `IX_feedback_items_read_by_user_id` | `read_by_user_id` | Hayır |
| `feedback_items` | `IX_feedback_items_status_changed_by_user_id` | `status_changed_by_user_id` | Hayır |
| `feedback_items` | `ix_feedback_items_created_at_utc` | `created_at_utc` | Hayır |
| `feedback_items` | `ix_feedback_items_created_by_user_id` | `created_by_user_id` | Hayır |
| `feedback_items` | `ix_feedback_items_warehouse_status_created` | `warehouse_no, status, created_at_utc` | Hayır |
| `green_grocer_order_line_snapshots` | `IX_green_grocer_order_line_snapshots_created_by_user_id` | `created_by_user_id` | Hayır |
| `green_grocer_order_line_snapshots` | `IX_green_grocer_order_line_snapshots_updated_by_user_id` | `updated_by_user_id` | Hayır |
| `green_grocer_order_line_snapshots` | `ix_green_grocer_order_snapshots_date_target_stock` | `order_date, target_warehouse_no, stock_code` | Hayır |
| `green_grocer_order_line_snapshots` | `ix_green_grocer_order_snapshots_document` | `document_serie, document_order_no` | Hayır |
| `green_grocer_order_line_snapshots` | `ux_green_grocer_order_snapshots_order_line_guid` | `warehouse_order_line_guid` | Evet |
| `green_grocer_product_case_profiles` | `IX_green_grocer_product_case_profiles_created_by_user_id` | `created_by_user_id` | Hayır |
| `green_grocer_product_case_profiles` | `IX_green_grocer_product_case_profiles_updated_by_user_id` | `updated_by_user_id` | Hayır |
| `green_grocer_product_case_profiles` | `ix_green_grocer_product_case_profiles_active_stock_code` | `is_active, stock_code` | Hayır |
| `green_grocer_product_case_profiles` | `ux_green_grocer_product_case_profiles_stock_code` | `stock_code` | Evet |
| `green_grocer_shipment_line_records` | `ix_green_grocer_shipment_records_snapshot` | `order_line_snapshot_id` | Hayır |
| `green_grocer_shipment_line_records` | `ux_green_grocer_shipment_records_request_line` | `client_request_id, warehouse_order_line_guid` | Evet |
| `mikro_api_write_audits` | `ix_mikro_api_write_audits_correlation_id` | `correlation_id` | Hayır |
| `mikro_api_write_audits` | `ix_mikro_api_write_audits_document_created` | `document_serie, document_order_no, created_at_utc` | Hayır |
| `mikro_api_write_audits` | `ix_mikro_api_write_audits_flow_created` | `document_flow_id, created_at_utc` | Hayır |
| `mikro_api_write_audits` | `ix_mikro_api_write_audits_status_created` | `status, created_at_utc` | Hayır |
| `mikro_api_write_audits` | `ix_mikro_api_write_audits_trace_status` | `trace_key, status` | Hayır |
| `mikro_api_write_audits` | `ix_mikro_api_write_audits_warehouse_created` | `warehouse_no, created_at_utc` | Hayır |
| `mikro_api_write_audits` | `ux_mikro_api_write_audits_request_id` | `request_id` | Evet |
| `mobile_offline_sync_requests` | `ix_mobile_offline_sync_requests_operation_warehouse_updated` | `operation_code, warehouse_no, updated_at_utc` | Hayır |
| `mobile_offline_sync_requests` | `ix_mobile_offline_sync_requests_status_created` | `status, created_at_utc` | Hayır |
| `mobile_offline_sync_requests` | `ix_mobile_offline_sync_requests_status_updated` | `status, updated_at_utc` | Hayır |
| `mobile_offline_sync_requests` | `ux_mobile_offline_sync_requests_operation_user_request` | `operation_code, requested_by_user_id, client_request_id` | Evet |
| `safe_write_review_audits` | `IX_safe_write_review_audits_reviewed_by_user_id` | `reviewed_by_user_id` | Hayır |
| `safe_write_review_audits` | `ix_safe_write_review_audits_reviewed_at` | `reviewed_at_utc` | Hayır |
| `safe_write_review_audits` | `ix_safe_write_review_audits_write_reviewed` | `safe_write_id, reviewed_at_utc` | Hayır |
| `stock_anomalies` | `ix_stock_anomalies_manager_status_last_detected` | `product_manager_code, status, last_detected_at_utc` | Hayır |
| `stock_anomalies` | `ix_stock_anomalies_type_status_last_detected` | `type, status, last_detected_at_utc` | Hayır |
| `stock_anomalies` | `ix_stock_anomalies_warehouse_status_last_detected` | `warehouse_no, status, last_detected_at_utc` | Hayır |
| `stock_anomalies` | `ux_stock_anomalies_source_key` | `source_key` | Evet |
| `stock_anomaly_events` | `ix_stock_anomaly_events_anomaly_occurred` | `stock_anomaly_id, occurred_at_utc` | Hayır |
| `terminal_installations` | `IX_terminal_installations_user_id` | `user_id` | Hayır |
| `terminal_installations` | `ix_terminal_installations_build_last_seen` | `build_number, last_seen_at_utc` | Hayır |
| `terminal_installations` | `ix_terminal_installations_warehouse_last_seen` | `warehouse_no, last_seen_at_utc` | Hayır |
| `terminal_installations` | `ux_terminal_installations_device_id` | `device_id` | Evet |
| `trendyol_go_batch_follow_up_tasks` | `IX_trendyol_go_batch_follow_up_tasks_batch_request_id` | `batch_request_id` | Evet |
| `trendyol_go_batch_follow_up_tasks` | `IX_trendyol_go_batch_follow_up_tasks_status_next_attempt_at_utc` | `status, next_attempt_at_utc` | Hayır |
| `trendyol_go_branch_pos_price_sync_tasks` | `IX_trendyol_go_branch_pos_price_sync_tasks_status_next_attempt_at_utc` | `status, next_attempt_at_utc` | Hayır |
| `trendyol_go_brand_mappings` | `IX_trendyol_go_brand_mappings_is_active_trendyol_brand_id` | `is_active, trendyol_brand_id` | Hayır |
| `trendyol_go_brand_mappings` | `IX_trendyol_go_brand_mappings_mikro_brand_code` | `mikro_brand_code` | Evet |
| `trendyol_go_categories` | `IX_trendyol_go_categories_is_active_is_leaf_name` | `is_active, is_leaf, name` | Hayır |
| `trendyol_go_category_mappings` | `IX_trendyol_go_category_mappings_is_active_category_id` | `is_active, category_id` | Hayır |
| `trendyol_go_category_mappings` | `IX_trendyol_go_category_mappings_mapping_key` | `mapping_key` | Evet |
| `trendyol_go_product_barcode_mappings` | `IX_trendyol_go_product_barcode_mappings_store_id_stock_code_unit_pointer` | `store_id, stock_code, unit_pointer` | Evet |
| `trendyol_go_product_barcode_mappings` | `IX_trendyol_go_product_barcode_mappings_store_id_trendyol_barcode` | `store_id, trendyol_barcode` | Evet |
| `trendyol_go_product_brand_overrides` | `IX_trendyol_go_product_brand_overrides_is_active_trendyol_brand_id` | `is_active, trendyol_brand_id` | Hayır |
| `trendyol_go_product_brand_overrides` | `IX_trendyol_go_product_brand_overrides_stock_code` | `stock_code` | Evet |
| `trendyol_go_product_category_overrides` | `IX_trendyol_go_product_category_overrides_is_active_category_id` | `is_active, category_id` | Hayır |
| `trendyol_go_product_category_overrides` | `IX_trendyol_go_product_category_overrides_stock_code` | `stock_code` | Evet |
| `trendyol_go_store_settings` | `IX_trendyol_go_store_settings_is_active` | `is_active` | Hayır |
| `trendyol_go_store_settings` | `IX_trendyol_go_store_settings_warehouse_no` | `warehouse_no` | Evet |
| `uyumsoft_inbox_invoices` | `ix_uyumsoft_inbox_invoices_create_date` | `create_date` | Hayır |
| `uyumsoft_inbox_invoices` | `ix_uyumsoft_inbox_invoices_invoice_date` | `invoice_date` | Hayır |
| `uyumsoft_inbox_invoices` | `ix_uyumsoft_inbox_invoices_order_document_id` | `order_document_id` | Hayır |
| `uyumsoft_inbox_invoices` | `ix_uyumsoft_inbox_invoices_processed_printed` | `is_processed, is_printed` | Hayır |
| `uyumsoft_inbox_invoices` | `ux_uyumsoft_inbox_invoices_document_id` | `document_id` | Evet |
<!-- END AUTO-GENERATED INDEXES -->

## Geçmiş ölçümler ve sorgu notları

Aşağıdaki kayıtlar ilk inceleme ve sonraki tarihli çalışmaların sonuçlarıdır. Canlı sunucunun bugünkü durumunu göstermez.

## Son Gelen Etiket Urunleri - 22.12.2026

- `son-gelen-urunler` sorgusunda depo 116 icin onceki plan 50 ve 200 urunde de yaklasik 231 milyon hareket taramayi planliyordu; 200 urun kodu sorgusu 30 saniyede zaman asimina ulasti.
- `IX_FR_STH_EtiketSonGelen`, giris deposu ve stok koduna gore kapsayici, filtreli bir indekstir. Yalniz pozitif miktarli normal firma/depo girisi adayi hareketlerini (`sth_tip IN (0,2)`, `sth_evraktip IN (3,13,17)`) kapsar; perakende satislar indeksin disindadir.
- Sorguda ayni hareket turleri acik kosul olarak bulunmalidir. Bunlar mevcut is kuralinin sonucunu degistirmez; SQL Server'in filtreli indeksi secmesini saglar. Eski API sorgusu bu dar indeksi kullanamayabilir; indeksle birlikte ilgili API guncellemesi de yayinlanmalidir.
- Kurulum SQL'i `docs/UYGULAMA_INDEXLERI.sql` dosyasindaki isaretli tek bloktur. Mevcut indeksleri degistirmez; tekrar calistirilabilir. `ONLINE=ON`, `MAXDOP=1` ve dosyanin 5 saniyelik kilit siniri kullanilir.
- 22.12.2026 canli kurulum denemesinde once `%100` seviyesinde duraklamis `NDX_STOK_HAREKETLERI_13` yenilemesi dusuk oncelikli `RESUME` ile tamamlandi. Yeni etiket indeksinin ilk kurulumu 5 saniyelik kilit sinirina takilip iptal oldu. Kullanici API'yi durdurduktan sonraki ikinci deneme 514 saniyede basariyla tamamlandi; indeks etkin, 13.305.040 satir ve yaklasik 1.005 MB boyutundadir. Calisan oturumlar sonlandirilmadi.
- Kurulum sonrasi depo 116 / 200 urun icin yeni EF sorgusunun ipucusuz plani `IX_FR_STH_EtiketSonGelen` uzerinde `Index Seek` secti. Canli salt okunur olcumde urun kodu SQL'i 414 ms, kodlari EF ile getirme 1.541 ms, etiket/fiyat/promosyon asamasi 1.369 ms surdu; iki asama toplami yaklasik 2,9 saniyedir. Bunlar HTTP ucundan uca olcumu degildir; API baslatilmadan yeni sorgu ve mevcut etiket sorgu bilesenleriyle olculmustur. Varsayilan 200 urun siniri korunmustur.
- SQL Server 2017, `CREATE INDEX ... ONLINE` icin `WAIT_AT_LOW_PRIORITY` secenegini desteklemez; bu secenek yeni indeks olusturmada SQL Server 2022 ile gelir. Ayrinti: https://learn.microsoft.com/en-us/sql/t-sql/statements/create-index-transact-sql . Kilit siniri kaldirilarak sinirsiz bekleme yapilmamalidir.
- Geri alma gerektiginde yalniz `DROP INDEX IX_FR_STH_EtiketSonGelen ON dbo.STOK_HAREKETLERI;` calistirilir. Sonuc sayisi, siralama, kabul kurallari ve etiket fiyat sorgusu korunur; yeni tablo, onbellek veya worker eklenmez.

## Kisa Sonuc

- Liste sorgularinin tamami SQL tarafinda filtreleniyor ve belge bazinda
  toplulastiriliyor. Firma hareket listesindeki karsi depo secimi ile virman
  listesi de artik tum kalemleri API bellegine tasimiyor.
- Detay sorgulari seri + sira + belge tipi ile daraliyor. Mikro'nun standart
  evrak indexleri bu erisim yolunu karsiliyor.
- Read-back sorgulari trace anahtari ve satir icerigini birlikte dogruluyor.
  Bu sorgulara `NOLOCK` eklenmemelidir.
- Canli veritabaninda `READ_COMMITTED_SNAPSHOT` kapali. Bu nedenle uzun liste
  sorgularinda kontrollu `ReadUncommitted` bloklamayi azaltir; ancak kirli,
  eksik, tekrarlanmis veya birbiriyle tutarsiz satir okuma ihtimali vardir.
- Yeni genis index eklenmedi. Firma mal kabul ve firma cikis listelerinin mevcut
  indexlerine yalniz `sth_satirno` include alani ekleyen guvenli upgrade
  05.11.2026 tarihinde canlida uygulandi.
- Sayim listesi depo filtresini ayri SQL kosulu olarak uretir; opsiyonel `OR`
  kalibi kaldirildigi icin `NDX_SAYIM_SONUCLARI_02` erisim yolu korunur.
- Onerilen depo siparisi analizi satisi tarih aralikli hareketlerden, anlik stogu
  `STOK_HAREKETLERI_OZET` tablosundan okur ve gelecege tarihli hareketleri geri
  dusurur. Canli 56 -> 146 karsilastirmasinda eski ve yeni sorgunun 63 satiri
  birebir ayni, sureler 20,7 sn ve 3,2 sn olarak olculmustur.

## Sorgu Envanteri

### Liste sorgulari

| Alan | Ana tablo | Temel filtre / gruplama | Index | Sonuc |
|---|---|---|---|---|
| Firma mal kabul | `STOK_HAREKETLERI` | giris depo + `sth_tarih`, tip 13/0/normal | `IX_FR_STH_FirmaMalKabul_Liste` | SQL gruplama; ilk depo satiri SQL'de seciliyor |
| Firma sevk / iade | `STOK_HAREKETLERI` | cikis depo + iade tipi + belge tarihi, tip 1/1 | `IX_FR_STH_FirmaCikis_Liste` | SQL gruplama; ilk depo satiri SQL'de seciliyor |
| Giden depo sevk | `STOK_HAREKETLERI` | cikis depo + hareket tarihi, tip 17 | `IX_FR_STH_DepoSevkCikis_Liste` | SQL gruplama |
| Gelen / nakliyedeki sevk | `STOK_HAREKETLERI` | nakliye veya giris depo + hareket tarihi | `IX_FR_STH_DepoSevkNakliye_Liste`, `IX_FR_STH_DepoSevkGiris_Liste` | SQL gruplama |
| Zayiat / masraf | `STOK_HAREKETLERI` | cikis depo + cins + belge tarihi, tip 0/1 | `IX_FR_STH_StokFisi_Liste` | SQL gruplama |
| Virman | `STOK_HAREKETLERI` | cikis depo + belge tarihi, tip 6/cins 3 | `IX_FR_STH_Virman_Liste` | SQL belge + hareket tipi ozeti; API'ye belge basina en fazla iki satir gelir |
| Verilen / alinan depo siparisi | `DEPOLAR_ARASI_SIPARISLER` | giris veya cikis depo + siparis tarihi | `IX_FR_DAS_GirisTarih_Liste`, `IX_FR_DAS_CikisTarih_Liste` | SQL gruplama |
| Verilen / alinan firma siparisi | `SIPARISLER` | depo + tip/cins + tarih | Mikro standart siparis indexleri | SQL gruplama |
| Sayim sonucu | `SAYIM_SONUCLARI` | tarih + opsiyonel depo | `NDX_SAYIM_SONUCLARI_02` | SQL gruplama; yeni index icin yeterli kullanim kaniti yok |
| Onerilen depo siparisi analizi | `STOK_HAREKETLERI`, `STOK_HAREKETLERI_OZET` | son gunlerde satis + kaynak/hedef anlik stok | `NDX_STOK_HAREKETLERI_02`, `NDX_STOK_HAREKETLERI_OZET_01` | Aday ve tuketim gecici tablolarda daraltilir; tum hareket gecmisi stok icin yeniden taranmaz |

`CompanyMovementListQueryExecutor` daha once ikinci bir sorguda tarih araligindaki
tum hareketleri alip C# tarafinda ilk depo satirini seciyordu. Artik SQL yalniz
belge basina ilk satiri dondurur. Bu nedenle mevcut firma liste indexlerinde
`sth_satirno` include alani gerekir.

`VirmanListQueryExecutor` daha once tum virman kalemlerini API'ye tasiyip C#
tarafinda grupluyordu. Artik SQL belge + hareket tipi bazinda sayi ve toplam
uretir; C# yalniz bu kucuk ozetleri tek belgeye birlestirir.

### Detay sorgulari

| Alan | Kimlik filtresi | Kullanilan erisim yolu | NOLOCK |
|---|---|---|---|
| Firma hareket detayi | seri + sira + evrak/hareket/iade tipi + depo | `NDX_STOK_HAREKETLERI_05` | Kullanilmaz |
| Depo sevk detayi | seri + sira + evrak tipi + depo | `NDX_STOK_HAREKETLERI_05` | Kullanilmaz |
| Zayiat / masraf detayi | seri + sira + evrak/hareket/cins + depo | `NDX_STOK_HAREKETLERI_05` | Kullanilmaz |
| Virman detayi | seri + sira + evrak/cins + depo | `NDX_STOK_HAREKETLERI_05` | Kullanilmaz |
| Depo siparis detayi | seri + sira + yon deposu | `NDX_DEPOLAR_ARASI_SIPARISLER_05` | Kullanilmaz |
| Firma siparis detayi | tip + cins + seri + sira + depo | `NDX_SIPARISLER_06` | Kullanilmaz |
| Sayim detayi | depo + evrak no + tek gun | `NDX_SAYIM_SONUCLARI_02` | Kullanilmaz |

Detay sorgulari bir evrakin tum kalemlerini tutarli gostermek zorundadir. Kirli
okuma kullanilirsa ayni cevap icinde header ve satir toplamlarinin farkli commit
anlarindan gelmesi mumkundur.

### Create read-back ve recovery sorgulari

| Akis | Birinci arama | Ikinci dogrulama | Index |
|---|---|---|---|
| Firma mal kabul | `sth_eticaret_kanal_kodu` trace | seri/sira ile tum satir icerigi | `IX_FR_STH_FirmaMalKabul_Trace`, `NDX_STOK_HAREKETLERI_05` |
| Firma sevk / iade | trace ve belge kimligi | stok, miktar, depo, cari, satir sayisi | standart evrak indexi + liste indexi |
| Depo sevk / iade | trace anahtari | seri/sira ve tam satir eslesmesi | `IX_FR_STH_DepoSevk_Trace`, `IX_FR_STH_DepoIade_Trace`, `IX_FR_STH_DepoSevk_Duplicate` |
| Zayiat / masraf | trace anahtari | seri/sira ve kalem eslesmesi | `IX_FR_STH_StokFisi_Trace`, `NDX_STOK_HAREKETLERI_05` |
| Virman | trace anahtari | giris/cikis ciftleri ve kalem eslesmesi | stok hareket trace/standart evrak erisim yolu |
| Depo siparisi | `ssip_special1/2/3` trace | seri/sira ve satir eslesmesi | `IX_Furpa_SafeCreateTrace_WarehouseOrder`, `NDX_DEPOLAR_ARASI_SIPARISLER_05` |
| Firma siparisi | `sip_eticaret_kanal_kodu` trace | seri/sira ve satir eslesmesi | `IX_Furpa_SafeCreateTrace_CompanyOrder`, `NDX_SIPARISLER_06` |

Read-back sorgulari API timeout sonrasinda Mikro kaydinin gercekten olusup
olusmadigina karar verir. `NOLOCK` burada yarim evraki tamamlanmis veya tamamlanmis
evraki yokmus gibi gosterebilir. Sonuc duplicate belge ya da gereksiz destek
durumu olabilecegi icin bu akislar `ReadCommitted` kalmalidir.

## NOLOCK Karari

| Sorgu turu | Karar | Gerekce |
|---|---|---|
| Salt okunur liste | Yalniz kontrollu olarak kullanilabilir | Kisa sureli goruntu sapmasi kabul edilebilir; yazan Mikro kullanicilarini bloke etmez |
| Detay | Kullanilmaz | Header, satir ve toplamlar ayni tutarli veriyi temsil etmeli |
| Create read-back / recovery | Kesinlikle kullanilmaz | Duplicate onleme karari kirli okumaya dayanmamali |
| Numara uretme / duplicate kontrolu | Kesinlikle kullanilmaz | Eszamanli kayit guvenligini bozar |
| Rapor / finansal mutabakat | Varsayilan olarak kullanilmaz | Toplamlar commit edilmis veriyle hesaplanmali |

`NOLOCK`, kotu execution planini veya taramayi hizli bir seek'e cevirmez. Yalniz
kilit beklemesini azaltir. Kalici cozum; secici filtre, SQL tarafinda gruplama ve
sorguyla ayni anahtar sirasina sahip dar index kullanmaktir.

İzolasyon kararını sorgunun kendisinden doğrulayın. Örneğin fatura görüntülemenin bilgi amaçlı Mikro eşleştirmesi `READUNCOMMITTED` kullanır. Bu sonucu tek başına mali mutabakat, stok yazma veya mükerrer kayıt kararı için kullanmayın.

## Mikro indeksleri • Kasım 2026 ölçümü

Kullanim sayaclari SQL Server'in 05.11.2026 08:57 acilisindan sonraki degerlerdir;
uzun donem kullanim karari icin tek basina yeterli degildir.

| Index | Tablo | Boyut MB | Seek / Scan | Amac | Durum |
|---|---|---:|---:|---|---|
| `IX_FR_STH_FirmaMalKabul_Liste` | STOK_HAREKETLERI | 684.5 | Rebuild sonrasi 8 / 0 | Firma mal kabul listesi | Aktif; `sth_satirno` include uygulandi |
| `IX_FR_STH_FirmaCikis_Liste` | STOK_HAREKETLERI | 149.8 | Rebuild sonrasi 10 / 0 | Firma sevk/iade listesi | Aktif; `sth_satirno` include uygulandi |
| `IX_FR_STH_FirmaMalKabul_Trace` | STOK_HAREKETLERI | 27.5 | 5 / 0 | Mal kabul recovery trace | Aktif |
| `IX_FR_STH_DepoSevkCikis_Liste` | STOK_HAREKETLERI | 1640.3 | 155 / 0 | Giden sevk listesi | Aktif |
| `IX_FR_STH_DepoSevkNakliye_Liste` | STOK_HAREKETLERI | 1647.8 | 44 / 13 | Nakliyedeki/gelen sevk | Aktif |
| `IX_FR_STH_DepoSevkGiris_Liste` | STOK_HAREKETLERI | 1648.6 | 15 / 0 | Gelen sevk giris deposu | Aktif |
| `IX_FR_STH_DepoSevk_Trace` | STOK_HAREKETLERI | 263.5 | 1 / 0 | Depo sevk recovery trace | Aktif |
| `IX_FR_STH_DepoSevk_Duplicate` | STOK_HAREKETLERI | 1537.4 | 19 / 0 | Son create duplicate kontrolu | Aktif |
| `IX_FR_STH_StokFisi_Liste` | STOK_HAREKETLERI | 267.2 | 30 / 0 | Zayiat/masraf listesi | Aktif |
| `IX_FR_STH_StokFisi_Trace` | STOK_HAREKETLERI | 112.9 | 0 / 0 | Zayiat/masraf recovery | Aktif, kisa sayac penceresi |
| `IX_FR_STH_Virman_Liste` | STOK_HAREKETLERI | 61.7 | 11 / 0 | Virman listesi | Aktif |
| `IX_FR_STH_AXATA_G01_SipUid` | STOK_HAREKETLERI | Canli sorgudan okunur | Yeni | AXATA G01 siparis GUID read-back | Aktif |
| `IX_FR_DAS_GirisTarih_Liste` | DEPOLAR_ARASI_SIPARISLER | 825.2 | 46 / 0 | Verilen depo siparisi | Aktif |
| `IX_FR_DAS_CikisTarih_Liste` | DEPOLAR_ARASI_SIPARISLER | 824.8 | 14 / 0 | Alinan depo siparisi | Aktif |
| `IX_Furpa_SafeCreateTrace_WarehouseOrder` | DEPOLAR_ARASI_SIPARISLER | 607.5 | 0 / 0 | Depo siparisi trace | Aktif, kisa sayac penceresi |
| `IX_Furpa_SafeCreateTrace_CompanyOrder` | SIPARISLER | 41.3 | 4 / 0 | Firma siparisi trace | Aktif |
| `IX_FR_STHEK_SubeSipUid` | STOK_HAREKETLERI_EK | 268.9 | 2 / 0 | Siparis-sevk baglantisi | Aktif |
| `IX_FR_FID_EtiketFiyatDegisikligi` | STOK_FIYAT_DEGISIKLIKLERI | 3133.8 | 104 / 0 | Etiket fiyat degisikligi | Aktif |

Mikro'nun mevcut standart indexlerinden uygulamanin kritik olarak kullandiklari:

| Index | Boyut MB | Seek / Scan | Kullanim |
|---|---:|---:|---|
| `NDX_STOK_HAREKETLERI_05` | 9867.0 | 1921 / 0 | Stok hareket detaylari, seri/sira read-back |
| `NDX_STOK_HAREKETLERI_07` | 9794.6 | 172 / 0 | Fatura UID ile stok satirlari |
| `NDX_DEPOLAR_ARASI_SIPARISLER_05` | 339.1 | 73 / 0 | Depo siparisi detayi |
| `NDX_SIPARISLER_06` | 23.3 | 15 / 0 | Firma siparisi detayi |
| `NDX_SAYIM_SONUCLARI_02` | 52.2 | 4 / 0 | Sayim tarih/depo/evrak detayi |
| `NDX_CARI_HESAP_ADRESLERI_02` | 22.2 | 1013 / 3 | Cari adres joini |

## Diğer veritabanları • Kasım 2026 ölçümü

| Veritabani | Index | Durum / amac |
|---|---|---|
| Furpa | `IX_FR_Summaries_DateBranch` | Aktif; icmal tarih/sube listesi |
| Furpa | `IX_FR_Summaries_Document` | Aktif; icmal belge detayi |
| Furpa | `IX_FR_BanknoteMovements_Document` | Aktif; banknot belge detayi |
| Furpa | `IX_FR_GiftCheckMovements_Document` | Aktif; hediye ceki belge detayi |
| Furpa | `IX_CashRegisterDetails_CashNo_PaymentTypeNo` | Aktif; kasa/POS odeme tipi eslesmesi |
| FurpaMerkezDb | `IX_edespatch_submissions_document_key` | Aktif, unique; belge kimligi |
| FurpaMerkezDb | `IX_edespatch_submissions_document_no` | Aktif, unique; belge numarasi |
| FurpaMerkezDb | `IX_edespatch_submissions_status_next_attempt_at_utc` | Aktif; worker kuyrugu |
| FurpaMerkezDb | `IX_edespatch_submissions_uuid` | Aktif, unique; e-belge UUID |
