# Terminal cihazlarını izleme

**Ayar İşlemleri → Terminal Cihazları** ekranı son bildirimi gösterir. Bağlantısı kesilmiş bir cihazda pil, boş alan ve bekleyen evrak sayısı değişmiş olabilir. Önce ölçüm tarihini kontrol edin.

| Sekme | Ne kontrol edilir? |
| --- | --- |
| Genel Bakış | Son kullanım, sürüm ve depo dağılımı. Uyarı kartına tıklayınca ilgili liste açılır. |
| Cihazlar | Depo, kullanıcı, kurulum kimliği, sürüm, son bağlantı ve boş alan. |
| Donanım ve Ekran | Fiziksel çözünürlük (px), yoğunluk (dpi), uygulama ve kullanılabilir alan (dp), yazı ölçeği, RAM ve Android güvenlik yaması. Ekran taşması için kullanılabilir genişliğe ve yazı ölçeğine bakın. |
| Depolama ve Güncelleme | Boş alan, uygulama önbelleği, mevcut sürümde bildirilen son APK indirme, doğrulama veya kurulum başlatma hatası. |
| Senkronizasyon | Son oturumdaki kullanıcı ve depoya ait bekleyen evraklar, en eski bekleme, son başarılı evrak aktarımı, bağlantı türü, pil ve şarj durumu. |

## Sayılar nasıl yorumlanır?

- **Kontrol edilecek cihazlar** 500 MiB altı boş alan, APK hatası veya bekleyen evrak koşullarından en az birini sağlayan cihazlardır. Aynı cihaz toplamda bir kez sayılır. 500 MiB bir uyarı eşiğidir. APK kurulumunun mümkün olup olmadığını tek başına göstermez.
- **Bekleyen evraklar** gönderilmiş sayım ve firma kabul kayıtları ile açık kayıt istekleridir. Aynı istek bir kez sayılır. Gönderilmemiş taslaklar, kapatılan ve tamamlanan istekler dahil edilmez. Eski kayıtta ilk bekleme tarihi yoksa eldeki güncelleme zamanı kullanılır. Bekleyen işlem varsa uygulama verilerini temizlemeden önce terminalden işlem sonucunu kontrol edin.
- **Son başarılı aktarım** takip edilen evrakın başarıyla kaydedildiği veya sonucunun doğrulandığı zamandır. İptal, oturum açma ve cihaz bildirimi bu zamanı ilerletmez.
- **Ölçüm yok** bilgiyi göndermeyen eski sürümlerde veya ölçülemeyen alanlarda görülebilir. Bildirilmiş sıfır değeri korunur. Özet, seçili depo kapsamını gösterir. Liste filtreleri ve satır sınırı özet sayılarını değiştirmez.

## Teknik işleyiş ve yayın

1. AuthDb üzerinde önce API projesindeki `docs/TERMINAL_DEPOLAMA_AUTHDB.sql` geçişinin uygulandığını doğrulayın. Ardından EF geçişi `20261229081433_AddTerminalDiagnostics` veya API projesindeki `docs/TERMINAL_TANI_AUTHDB.sql` betiği ile şemayı güncelleyin. İki yöntemi birlikte çalıştırmak gerekmez.
2. API ve Angular sürümlerini yayınlayın. Mevcut liste, detay ve depo yetkileri geçerlidir. Liste isteğinde `attention` için `any`, `pending`, `storage` veya `update` kullanılabilir.
3. Güncellenmiş terminal uygulamasını kurun. Başarılı girişte ve doğrulanmış uygulama güncellemesinde bildirim tetiklenir. Oturum geri yüklendiğinde veya yenilendiğinde son bildirimden altı saat geçmişse ya da sürüm değişmişse tekrar gönderilir. Uygulama kapalıyken periyodik ölçüm yapılmaz.
4. `POST /api/terminal-installations/heartbeat` içindeki isteğe bağlı `diagnostics` nesnesi mevcut `terminal_installations` satırını günceller. Geçmiş tablosu tutulmaz. Aynı kullanıcı ve depoda bu nesneyi göndermeyen sürüm önceki ölçümü silmez. Kullanıcı veya depo değiştiğinde önceki oturuma ait ölçüm temizlenir.
5. İlk güncellemeden sonra bir cihazda ölçüm tarihi, ekran alanı ve pil bilgisini karşılaştırın. Ekranın kullanılabilir alanı sistem kenar boşluklarını hariç tutar. Yazı ölçeği 16 mantıksal piksel üzerinden ölçülür. Cihaz tanısına evrak içeriği, ham hata mesajı, ağ adı, MAC, GPS veya IMEI eklenmez.
