# API logları ve yavaş işlem takibi

## 1. İnceleme sonucu

25–28 Aralık 2026 örneği sekiz dosyadan oluşuyor. Bilgi logları 26 ve 27 Aralık ile 28 Aralık sabahını, uyarılar 25–27 Aralık günlerini, hata dosyaları 25 ve 28 Aralık günlerini kapsıyor. Eksik günlerin hata sayısı bilinmiyor.

Aşağıdaki ölçüm eski bilgi kayıtlarına yalnız yeni HTTP filtresini uygular. MB hesabında bir milyon bayt kullanıldı.

| Gün | Önce | Filtre sonrası | Kalan kayıtları GZip ile sıkıştırınca |
| --- | ---: | ---: | ---: |
| 26 Aralık | 124,14 MB | 18,06 MB | 2,66 MB |
| 27 Aralık | 96,23 MB | 8,37 MB | 1,30 MB |
| 28 Aralık, kısmi | 55,56 MB | 11,67 MB | 1,55 MB |
| Toplam | 275,94 MB | 38,10 MB | 5,51 MB |

469.961 bilgi kaydının 425.278'i filtreye takıldı. Bunların 148.776'sı tarayıcı ön kontrolüydü. Sıkıştırma ölçümü aynı örnek için bellek içinde yapıldı. Güncel dosyalar açık kaldığı için diskteki anlık toplam daha yüksek olur.

## 2. Yayın öncesi ayarlar

Üretimde kullanılan `appsettings.Production.json` dosyasındaki `Logging.File` bölümüne aşağıdaki alanları birleştirin. Sunucuya özel dosya Git ile taşınmaz. Ortam değişkenleri bu değerleri değiştirebilir.

```json
{
  "Logging": {
    "File": {
      "Enabled": true,
      "BasePath": "logs",
      "MinimumLevel": "Information",
      "FastReadThresholdMs": 1000,
      "UseBackgroundWriter": true,
      "MaintenanceEnabled": true,
      "InformationRetentionDays": 7,
      "WarningRetentionDays": 14,
      "ErrorRetentionDays": 30,
      "MaxFileSizeMb": 50,
      "MaxFolderSizeMb": 2048,
      "CompressOldFiles": true,
      "DiskWarningPercent": 80
    }
  }
}
```

1. `BasePath` göreliyse başlangıç noktası API uygulama klasörüdür. Klasörü yalnız bu API'ye ayırın. IIS uygulama havuzu hesabının okuma, yazma, yeniden adlandırma ve silme izinlerini kontrol edin.
2. İlk bakımdan önce saklanacak eski kayıtları ayrı bir arşive alın. **İlk çalışma mevcut dosyalara da saklama süresini uygular.** `MaintenanceEnabled` tanımlanmazsa temizlik kapalıdır.
3. API'yi yayınlayın. Yeni bir veritabanı tablosu veya indeks gerekmiyor. Etiket arama düzeltmesi için Angular ayrıca yayınlanır.
4. Ayar İşlemleri → Veritabanı İzleme → Workerlar bölümünde **API Log Bakımı** kaydını kontrol edin. İlk kontrol yaklaşık 30 saniye sonra, devamı saatlik yapılır. API duruyorsa bakım da durur.

## 3. Neler tutulur?

- HTTP özeti yalnız 1 saniyeden hızlı, 2xx dönen GET, HEAD ve OPTIONS isteklerinde atlanır. Eşik dahil yavaş istekler, yazmalar ve başarısız yanıtlar kaydedilir. HTTP özetine sorgu parametreleri yazılmaz. Atlananların sayısı bakım çalıştığında toplu raporlanır.
- Tarayıcı izin verilen CORS ön kontrolünü 10 dakika önbelleğe alabilir. Kimlik doğrulama ve işlem yetkileri her istekte uygulanmaya devam eder.
- İstemci iptali 499 olarak takip edilir. Beklenen iptal ve sınıflandırılmış iş hataları için gereksiz çağrı yığınları azaltıldı. Aynı isteğin kayıtlarını `correlationId` ile bulun.
- Bilgi kayıtları en fazla 100 kayıt veya 1 saniye bekleyen gruplar halinde yazılır. Kuyruk üst sınırı 4.096 kayıt ve yaklaşık 16 MiB metindir. Kuyruk taşarsa yeni bilgi kaydı atlanabilir. Normal kapanışta en fazla 5 saniye boşaltma beklenir. Ani kapanışta kuyruktaki kayıtlar kaybolabilir.
- Uyarılar ve hatalar doğrudan yazılır. Yazma kayıpları standart hata çıkışında hız sınırıyla ve bakım kontrolünde bildirilir. Dosya logları kalıcı işlem geçmişinin yerini tutmaz.
- 50 MiB sınırında aynı gün için numaralı dosya açılır. Tek başına büyük bir hata kaydı bölünmez.
- Yalnız adı ve ay klasörü eşleşen API dosyaları işlenir. Örnek olarak `2026-12/information-2026-12-26.001.log` ve bunun `.gz` arşivi kapsamdadır. Önceki günlere ait dosyalar son yazmadan 24 saat sonra sıkıştırılır. Saklama süresi dosya adındaki yerel takvim tarihine göre hesaplanır. Sıkıştırma süreyi yenilemez.
- Toplam 2 GiB hedefi aşılırsa en eski bilgi dosyalarından başlanır, ardından geçmiş uyarılar temizlenir. Bugünkü kayıtlar ve süresi dolmamış hata dosyaları korunur. Bu nedenle hedef geçici olarak aşılabilir. IIS erişim logları, HTTPERR, SQL Server ve başka uygulamaların dosyaları ayrıca yönetilmelidir.

## 4. Sorun olduğunda

| Belirti | İlk kontrol |
| --- | --- |
| Bakım kapalı | `Logging__File__Enabled`, `Logging__File__MaintenanceEnabled` ve etkin üretim dosyasını kontrol edin. |
| Kota aşıldı veya disk %80 dolu | Önce hangi dizinin büyüdüğünü ölçün. API klasöründe bugünkü kayıtların ve korunan hataların payına bakın. Hataların kaynağını giderin. |
| Dosya işlenemedi veya log yazımı doğrulanamadı | Boş alanı, uygulama havuzu izinlerini, aynı dosyayı kilitleyen programı ve standart hata çıkışını kontrol edin. |
| Tek bir isteğin ayrıntısı gerekiyor | Geçici olarak `FastReadThresholdMs=0` kullanın. İnceleme bitince 1000'e dönün. Parametreler yine kaydedilmez. |
| Bakımı durdurmak gerekiyor | `MaintenanceEnabled=false` sonraki bakım turlarını durdurur. Silinmiş kayıtları geri getirmez. `UseBackgroundWriter=false` bilgi kayıtlarını eşzamanlı yazmaya döndürür. |

## 5. İşlem sürelerini nasıl yorumlarız?

- **Firma mal kabulü** için `warehouse-create-lock`, `begin-transaction` ve `stock-movement-lock-wait` ayrı ölçülür. 500 ms üzerindeki aşamalarda deneme numarası görülür. Kilit alındıktan sonraki bölüm 2 saniyeyi bulursa `CommitConfirmed` ve süre kaydedilir. Zaman aşımında aynı saatlerdeki SQL engelleyici oturumlarını inceleyin. Seri ve sıra çakışmalarında önce Mikro'da mevcut evrakı doğrulayın.
- **E-irsaliye** için `QueueMs` gönderim sırasını, `NumberLockMs` numara kilidini, `NumberQueryMs` numara aramasını, `PrepareMs` hazırlığı ve `PersistAndUnlockMs` kayıt ile kilidin bırakılmasını gösterir. Uyumsoft gönderim süresi ayrıca yazılır. Depo kabulünden sonra PDF ve HTML erişiminde gerçek hedef depo doğrulanır.
- **Kasa satış karşılaştırması** için 2 saniyeden uzun okumalarda Mikro, Furpa, eski kasa Z ve şube adı sürelerini karşılaştırın. Z tutarı tek kaynaktan okunur. Z satırı yoksa kasa ayrımı sorgulanmaz. Yalnız Z bulunan şube korunur.
- **Etiket** için `MikroMs` ile `PromotionsMs` ayrıldı. Aynı şubeye eşzamanlı promosyon okumaları bir sorguyu paylaşır. 15 saniyelik promosyon önbelleği süresi korunur. Etiket eklerken süren aynı arama Enter ile yeniden başlatılmaz.
- **AXATA ve Trendyol** için ilk sorun, değişen neden ve son hata önemlidir. Aynı nedenle ertelenen işleri ilgili görev ekranında izleyin. Yeniden deneme şartları korunur.

İlk tam iş gününün ardından bilgi, uyarı ve hata dosyalarının boyutlarını, 499 sayısını ve yavaş işlem aşamalarını benzer yoğunluktaki bir günle karşılaştırın. Canlı çalışma planı görülmeden kilit süresi, tetikleyici veya indeks değiştirmeyin.
