# Shopigo promosyon yönetimi

**Ayar İşlemleri → Yeni Kasa Yönetim Ayarları → Promosyon Yönetimi** üzerinden kampanyaları ve grupları yönetin. İşlemler Shopigo'nun mevcut tablolarını kullanır.

## Örnek kampanya

1. **Yeni kampanya** ile ad, başlangıç ve bitiş saatini girin. Yalnız ilgili şubeleri işaretleyin. Genel bir kampanya için **Tüm şubeler** seçimini ayrıca yapın.
2. **Ürüne ürün fiyatı** tipinde barkod, stok kodu veya adla arama yapın. Excel'den tek sütun stok kodu da yapıştırabilirsiniz. Baştaki sıfırları koruyun. **Kodları ekle** düğmesi aynı kodu bir kez ekler.
3. Aynı stoktan 2 adet alındığında 1 adedin ücretsiz olması için alınan miktarı 2, indirimli miktarı 1, yüzdeyi 100 seçin. İlk satırın normal birim fiyatını 20 TL girerseniz örnek sepet 40 TL'den 20 TL'ye iner. Bu fiyat yalnız örnek hesap içindir.
4. **Pasif kaydet** ile kaydı oluşturun. **Pasif** listesinden detayları kontrol edin. **Yayınla** ile kapsamı onaylayın. Başlangıç tarihi ilerideyse kayıt planlananlar arasında görünür.
5. Shopigo durumu kasanın güncellemeyi aldığını kanıtlamaz. İlk kullanımda tek bir şubede uygun ve uygun olmayan sepetle kasa sonucunu kontrol edin.
6. Aktif veya planlanmış kampanyayı düzenlemek ya da arşivlemek için önce durdurun. Düzenleme tekrar pasif kaydeder. Arşivleme geçmiş kaydı korur. Başka kullanıcı kaydı değiştirdiyse listeyi yenileyip tekrar kontrol edin.

## Hangi kurallar destekleniyor?

| Kod | Seçim |
| --- | --- |
| PUF1 | Alınan ve indirimli stok kodları, miktarlar ve indirim |
| PTI1 | Müşteri grupları ve sepet alt sınırı |
| PUI1 | Ürün grupları ve en az alım miktarı |
| PUI2 | Alım grubu, tutar eşiği, indirimli ürün ve üst miktar |
| PUI3 | Alım ve indirim grupları, miktarlar ve tutar eşiği |

PTF1 ve PUI4 için doğrulanmış kayıt örneği bulunmadığından yazma kapalıdır. Ek ödeme, müşteri veya ürün kısıtları ve formda korunamayan eski kurallar salt okunur kalır. Etiket basımında mevcut PUF1 kuralları geçerlidir.

- Aynı dönem ve şubede ürün kampanyalarının ortak stokları, sepet kampanyalarının ortak müşteri grubu numaraları kontrol edilir. Bu kontrol farklı gruplardaki aynı müşteriyi veya kasanın indirimleri nasıl birleştireceğini belirlemez.
- Grup üyelerini 100'er kayıtla görüntüleyebilirsiniz. İşaretlenen çıkarmalar **Grubu kaydet** ile uygulanır. Bir işlemde eklenen ve çıkarılan toplam kod sayısı en fazla 1.000 olabilir. Aktif veya planlanan kampanyanın grubunu değiştirmeden önce kampanyayı durdurun.
- Hariç listesi bütün şubeleri etkiler. Ürünü listeden çıkarmak stok kartının kendi promosyon engelini kaldırmaz.

## Yetki ve kurulum

Projede `appsettings.Production.json` içinde `StartupTasks:ApplyAuthMigrations` ve `StartupTasks:SynchronizePermissionCatalog` kapalı. Sunucuda farklı ayar yoksa API dosyalarını güncellemek tek başına yetkileri eklemez. Önce AuthDB geçişini tamamlayın. Mevcut veritabanı en az `20261225080501_AddEtParcalamaPermissions` düzeyindeyse aşağıdaki komut yalnız promosyon geçişi için SQL dosyası üretir. Komut veritabanını güncellemez.

```powershell
dotnet ef migrations script 20261225080501_AddEtParcalamaPermissions 20261228084155_AddShopigoPromotionPermissions --context AuthDbContext --project ./src/FurpaMerkezApi.Infrastructure --startup-project ./src/FurpaMerkezApi.WebApi --idempotent --output ShopigoYetkiler.sql
```

1. AuthDB için `20261228084155_AddShopigoPromotionPermissions` geçişini uygulayın. Shopigo şemasına yeni tablo eklenmez. Shopigo bağlantısının ilgili tablolarda gerekli okuma ve yazma yetkileri bulunmalı.
2. API ve Angular'ı bu sırayla yayınlayın. Yeni izinler başlangıçta yöneticiye atanır. Yetki değişikliğinden sonra oturumu yenileyin.
3. Yönetim için menü listeleme ve `promosyon-list` gerekir. Rolün görevine göre `promosyon-create`, `promosyon-update`, `promosyon-publish` ve `promosyon-delete` izinlerini verin. Son ikisi sırasıyla yayınlama ve durdurmayı, arşivlemeyi kontrol eder.
4. Grup ve istisna yönetimi için `urun-gruplari`, `musteri-gruplari`, `promosyon-haric` ayrı yetkilerdir. Bunlar merkez genelindeki tanımları etkiler.
5. [Yeni Kasa Analizleri](YENI_KASA_ANALIZLERI.md) menüsünde rapor için liste izni ve `promosyon-analizi` gerekir. Depo kapsamını mevcut kullanıcı yetkileri belirler.
