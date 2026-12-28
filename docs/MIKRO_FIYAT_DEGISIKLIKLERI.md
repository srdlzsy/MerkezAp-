# Mikro fiyat değişiklikleri

**Düzeltme İşlemleri → Mikro Evrak Düzenleme → Kartlar → Fiyat Değişiklikleri**

Stok kartındaki kısayol seçili kodu taşır. Kodla fiyat görüntülemek için stok kartı düzenleme yetkisi gerekmez.

## Kullanım

1. Stok kodunu ve fiyat listesini seçin. Liste 1 mağaza satış, liste 3 Trendyol fiyatları için kullanılıyor. **Fiyatları getir** ile güncel fiyatlara ve yetkiniz varsa son 150 evrak satırına bakın. Görüntülenen depo filtresi geçmiş ve güncel fiyat listesini süzer.
2. Bir fiyatın **Düzenle** düğmesiyle hedef depo, birim ve planı forma alın. Alternatif olarak yeni fiyat girin. **Eski fiyatı forma al** önceki tutarı yeni bir işleme taşır. Eski evrak korunur.
3. Excel için ilk sayfada ilk iki sütuna **Stok Kodu** ve **Fiyat** yazın. Stok kodunu metin olarak kaydedin. Örneğin `006600` metni sıfırlarıyla korunur. Bir satırda bir ürün kullanın. En çok 2 MB, 500 ürün ve 5.000 ürün-depo eşleşmesi desteklenir. Tüm ürünlere aynı liste, birim, plan ve seçili depolar uygulanır.
4. **Uygulanacak depolar** bölümünü kontrol edin. Bölge veya tüm aktif depolar seçimi yalnız yetkili depoları kapsar. Liste 3 için **Trendyol açık şubeler** mevcut `bulk-dispatch-stores` yanıtını yetkili depo listesiyle kesiştirir. Bu seçim Trendyol erişimine de bağlıdır. Genel fiyat (depo 0) ayrı seçilir.
5. **Önizleme oluştur** ile farklı, yeni, aynı ve engelli satırları kontrol edin. %25 ve üzeri farklar ile döviz değişiklikleri uyarı olarak işaretlenir. Bir engelli satır bütün evrakı durdurur.
6. **Onayla ve evrak oluştur** adımında özeti kontrol edin. Sonuçta seri ve sıra gösterilir. Trendyol'a veya kasaya otomatik gönderim yapılmaz. Yanıt kesilirse tekrar denemeden önce geçmişi kontrol edin.

Fiyat pasifleştirme için ayrı yetki gerekir. Bu işlem fiyatı iptal eder, fiyat değişikliği evrakı üretmez. Pasif kaydı tekrar etkinleştirmek için Mikro'da kontrol gerekir.

## Yayın ve yetkiler

- AuthDb için `20261228104806_AddMikroPricePermissions` migration'ını uygulayın. API ve Angular'ı birlikte güncelleyin. Açık istemcilerde yetkileri ve sayfayı yenileyin. Mikro şemasına ek tablo veya indeks gerekmez.
- Menü erişimi ve `price-view` temel yetkilerdir. Ayrıca `price-manage` kayıt, `price-bulk-manage` birden fazla ürün veya depo, `price-history-view` geçmiş, `price-delete` pasifleştirme, `price-all-warehouses` diğer şubeler, `price-general-manage` genel fiyat değişikliği içindir. Önek `duzeltme-islemleri.mikro-evrak-duzenleme.` şeklindedir. Yönetici dışındaki roller için gerekli izinleri atayın.
- Yazma yolu `MikroWriteRouting:MicroDocumentEditing = Database` gerektirir. Diğer modlarda fiyat yazımı durur. `FiyatDegisikligiKaydetV2` için doğrulanmış bir test firması olmadığından canlı servise istek gönderilmez. Eski genel kayıt servisi fiyat evrakını garanti etmediği için kullanılmaz.

## İşlem kuralları

`POST fiyat-degisiklikleri/onizleme` ve `POST fiyat-degisiklikleri` aynı gövdeyi alır. İkincisine önizlemenin `previewVersion` değeri eklenir. API kökü `/api/duzeltme-islemleri/mikro-evrak-duzenleme` altındadır. Eski tekil ve toplu PUT çağrılarında da aynı kapsamla alınmış sürüm, DELETE için `expectedGuid` ve `expectedUpdatedAt` gerekir.

- Veri, kayıttan hemen önce tekrar okunur. Mevcut fiyat, döviz, satır kimliği veya son güncelleme değişmişse önizlemeyi yenilemek gerekir.
- Fiyat ve döviz aynıysa satırın tarihi ve değişiklik bayrağı korunur. Tüm satırlar aynıysa evrak üretilmez. Bir depoya ilk kez özel fiyat tanımlanırken varsa önceki genel fiyat evraka taşınır. Genel fiyatla aynı tutardaki yeni depo fiyatı da ayrı bir tanımdır.
- Liste 3 için `ONL`, diğer listeler için `FRP` serisi kullanılır. Seri kilidiyle sıra alınır, satırlar sıfırdan başlar. `STOK_SATIS_FIYAT_LISTELERI` ve `STOK_FIYAT_DEGISIKLIKLERI` aynı Mikro işleminde kaydedilir. Uygulanan değişiklikte `fid_yapildi_fl = 1` olur. AuthDb belge akışı kaydı Mikro işleminin dışındadır.
- Kilitli, iptal edilmiş, gizli, varyant bağlantılı veya aynı anahtara birden fazla eşleşmesi olan satırlar değiştirilmez. Stok hareketlerinde kilit, fatura bağlantısı veya belge numarasıyla birlikte e-irsaliye UUID işareti düzenleme ve silmeyi engeller.

## Kontrol sorgusu

```sql
SELECT TOP (150)
    fid_evrak_seri_no, fid_evrak_sira_no, fid_evrak_satir_no,
    fid_create_date, fid_depo_no, fid_stok_kod, fid_birim_pntr,
    fid_eskifiy_tutar, fid_yenifiy_tutar, fid_yapildi_fl, fid_iptal
FROM dbo.STOK_FIYAT_DEGISIKLIKLERI
WHERE fid_fiyat_no = 3 AND fid_stok_kod = N'006600'
ORDER BY fid_create_date DESC, fid_evrak_sira_no DESC, fid_evrak_satir_no;
```
