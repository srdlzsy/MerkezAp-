# Yeni Kasa Analizleri

Kasa İşlemleri → Yeni Kasa Analizleri ekranı Shopigo'daki tamamlanmış satışları inceler. Satış, tahsilat ve iade kayıtlarını değiştirmez.

## Şube seçimi

`GET /api/kasa-islemleri/yeni-kasa-analizleri/subeler` tarih veya depo parametresi almaz. `kasa-islemleri.yeni-kasa-analizleri.list` yetkisi gerekir. Kasa Ciro Aktarımı yetkisi gerekmez.

- Tüm depolara yetkili kullanıcı ekranı açtığında Angular şube listesini ayrıca yükler. Otomatik özet yenilemesi bu çağrıyı tekrarlamaz. İstek başarısız olursa kullanıcı hata mesajını görür ve yeniden deneyebilir.
- Tek depoya yetkili kullanıcı için Angular listeyi istemez. Doğrudan API çağrısında sunucu yalnız kullanıcının yetkili olduğu depoyu döndürür.
- API, silinmemiş ve depo numarası pozitif olan Shopigo şubelerini depo başına bir kez döndürür. Her kayıtta `branchNo` ve `branchName` bulunur. Şube listesi depo kapsamına göre ayrı ayrı 60 saniye önbellekte tutulur.

## Genel özet ve Angular bağlantısı

İlk açılışta ve otomatik yenilemede gösterge paneli verileri için tek özet isteği yeterlidir.

```http
GET /api/kasa-islemleri/yeni-kasa-analizleri/dashboard-ozet?startDate=2026-12-29&endDate=2026-12-29&warehouseNo=101
```

Bugünün özeti ve şube veya detay filtresi uygulanan sorgular her istekte yeniden hesaplanır. Tüm şubelerin filtresiz geçmiş gün özetleri API belleğinde 5 dakika tutulur. Geç gelen fiş ve iadeler bu sürenin sonunda özete yansır. Fiş ayrıntıları önbelleğe alınmaz.

Sağlık sekmesi için `registerHealth` dizisini kullanın. Aynı filtrelerle tekrar `saglik-ozeti` çağırmayın. Diğer sekmeleri açıldığında yükleyin. `list` ve `all-warehouses` kapsamı diğer sekmelerle aynıdır. Promosyon analizi kendi yetkisini kullanmaya devam eder.

| Alan | Ekranda nasıl kullanılmalı? |
| --- | --- |
| `registerCount`, `healthyRegisterCount`, `warningRegisterCount`, `criticalRegisterCount` | Satış görülen şube ve kasa çiftleri. Birden fazla gün seçildiğinde her kasa en yüksek günlük riskiyle bir kez sayılır. |
| `receiptCount`, `problemReceiptCount`, `criticalProblemCount` | Tüm fişler, en az bir sorunu olanlar ve yüksek önem düzeyinde sorunu olanlar. |
| `anomalyCount`, `topIssues[]` | Her sorun ayrı sayılır. Türler sıklık sırasıyla `type`, `severity` ve `count` içerir. |
| `cashierSummaryCount`, `registerHealth.length`, `paymentMethodCount` | Ciro, kasa ve ödeme tipi sekmelerinin filtrelenen dönemdeki satır sayıları. |
| `unknownPaymentMethodCount`, `unknownPaymentReceiptCount`, `unknownPaymentTotal` | Eşleşmeyen farklı ödeme yöntemi sayısı, etkilenen fişler ve yalnızca eşleşmeyen ödeme satırlarının tutarı. |
| `saleTotal`, `paymentTotal`, `differenceTotal`, `netDifference` | Satış, tahsilat, fiş bazında mutlak farkların toplamı ve satış eksi tahsilat. |
| `refundCount`, `refundTotal` | Seçili satışlara bağlı iade belge sayısı ve tutarı. Aynı alanlar ciro, kasa ve sağlık satırlarında da bulunur. |
| `lastSaleAt` | Son satışın Shopigo kayıt zamanı. Fiş yoksa `null`. |
| `hourlyTotals[]` | 0–23 arasında 24 öğe. Birden çok günde aynı saatler toplanır. `hour`, `receiptCount`, `problemReceiptCount`, `saleTotal` ve `paymentTotal` döner. |
| `silentRegisterCount`, `silentRegisters[]` | Seçilen dönemde hiç tamamlanmış fiş göndermeyen tanımlı kasalar. Bunları sağlık grafiğinden ayrı gösterin. |

Örnek yanıtın kısaltılmış bir bölümü aşağıdadır. Uygulamada saat dizisi her zaman 24 öğedir.

```json
{
  "receiptCount": 2,
  "problemReceiptCount": 1,
  "anomalyCount": 2,
  "saleTotal": 200,
  "paymentTotal": 190,
  "differenceTotal": 10,
  "netDifference": 10,
  "refundCount": 1,
  "refundTotal": 12.5,
  "topIssues": [
    { "type": "MissingPaymentAmount", "severity": "High", "count": 1 },
    { "type": "UnknownPaymentMethod", "severity": "Medium", "count": 1 }
  ],
  "hourlyTotals": [
    { "hour": 15, "receiptCount": 2, "problemReceiptCount": 1, "saleTotal": 200, "paymentTotal": 190 }
  ],
  "silentRegisterCount": 1,
  "silentRegisters": [
    { "warehouseNo": 101, "warehouseName": "Kaplıkaya", "cashRegisterNo": "2" }
  ]
}
```

- Tarih, şube, kasa, kasiyer, fiş numarası veya UUID ve kampanya filtreleri satış özetine uygulanır. `take` ve `onlyProblematic` özet tutarlarını ve sayaçlarını daraltmaz.
- **Fiş gelmeyen kasa** için güncel Shopigo şubesi, Furpa `CashRegistryDetails` ve `Sube_Kasa_Tanimlari` içindeki PAV cihazı şube ve kasa numarasıyla eşleştirilir. Bu gösterge tarih, şube ve kasa ile sınırlıdır. Bir kasiyer, fiş veya kampanya seçmek diğer kasaları sessiz göstermez. Geçmiş dönemlerde de güncel tanımlar kullanılır. Bu tablo ağ bağlantısının kesildiğini kanıtlamaz.
- **İadeler** özgün satışın tarihine, kasasına ve kasiyerine bağlanır. `sale_refunds.sale_uuid` ile eşleşen ve silinmemiş her iade bir kez sayılır. Sonradan yapılan iadeler eski satışın özetinde görünür. Satıştan veya tahsilattan ikinci kez düşülmez.

## Promosyon analizi

**Promosyon Analizi** sekmesinde tarih ve şube seçin. Kampanya numarasıyla sonuçları daraltabilirsiniz. **Fişleri gör** aynı kampanya, şube ve uygulanan filtrelerle Fiş Mutabakatı ekranını açar. Fiş listesi seçili limitle sınırlıdır.

Rapor, Shopigo fiş başlığında kampanya numarası bulunan tamamlanmış ve silinmemiş satışları toplar. Brüt sepet, fiş indirimi ve indirim sonrası sepet toplamı tüm fişe aittir. Yalnız ürün satırına kaydedilen promosyonlar bu rapora dahil olmaz. İadeler ayrıca incelenir. Kurallar için [Shopigo promosyon yönetimine](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/SHOPIGO_PROMOSYON_YONETIMI.md) bakın.

## Fiş kontrolü

1. Tarihi ve gerekiyorsa şube, kasa ve kasiyeri seçin. **Sağlık** sekmesinde kontrol edilecek kasa ve günleri bulun.
2. **Fiş Mutabakatı** sekmesinde **Sadece problemli** seçeneğini açıp listeleyin. Tek bir fiş için baştaki sıfırlar dahil tam fiş numarasını veya UUID'yi yazın. Arama tarih ve şube sınırları içinde, sonuç limiti uygulanmadan yapılır.
3. **Fiş Detayı** üzerinden ürünleri, miktarları, ödeme yöntemlerini ve varsa bağlı iadeleri karşılaştırın. Bir numara birden fazla fişe aitse ilgili satırın UUID'sini kullanın.
4. **Anomaliler** sekmesinde her sorun ayrı satırdır. Aynı fiş birkaç kez görünebilir. Satır tutarlarını toplayarak ciro hesaplamayın.

## Rakamlar nasıl okunur?

| Gösterge | Hesap |
| --- | --- |
| Satış | Shopigo fiş başlığındaki tutar |
| Tahsilat | Silinmemiş, iade işareti taşımayan ödemelerin toplamı. Ödemesiz satırları hariç tutulur. |
| Ödeme farkı | Satış eksi tahsilat. Pozitif değer eksik, negatif değer fazla görünen ödemeyi ifade eder. |
| Shopigo kalan | Satış kaydındaki `remaining_amount` bilgisidir. Tahsilata eklenmez. Ödeme farkıyla karşılaştırılabilir. |
| Satır farkı | Satış eksi geçerli ürün satırlarının toplamı |
| Sağlık özetindeki fark | Her fişin ödeme farkının mutlak değeri toplanır. +10 TL ve −10 TL birlikte 20 TL görünür. |
| Ciro ve kasa özetindeki net fark | Satış toplamından tahsilat toplamı çıkarılır. Aynı örnekte net fark sıfırdır. |
| Bağlı iadeler | Fiş UUID'sine bağlı silinmemiş iadeler, iade tarihiyle gösterilir. İlk satıştan tekrar düşülmez. |

Örneğin 100 TL'lik fişte 50 TL nakit ve 50 TL kart varsa iki ödeme de sayılır. **Ödeme Tipleri** sekmesinde fiş her iki yöntemde de birer kez görünür. Yöntemlerin fiş sayılarını toplamak tekil fiş adedini vermez.

## Veri kaynağı ve sınırlar

- Satış kaynağı `received_sales` tablosudur. `status = '4'`, `deleted_at IS NULL` ve `received_at` tarih aralığı uygulanır. Bitiş günü dahildir. Bu rapor iptal edilmiş işlemlerin dökümünü vermez.
- `sale_items` ve `payments` satışa `sale_uuid` ile bağlanır. Her iki tabloda da `deleted_at IS NULL` ve `refunded = 0` koşulları kullanılır.
- `payments.payment_method_id` ile `payment_methods.id` eşleştirilir. Yöntem kimliği eksikse yalnız tek bir yönteme ait aracı kodu kullanılır. Örneğin 14 kodunu tek başına Trendyol olarak yorumlamak mümkün değildir. Eşleşmeyen tutarlar inceleme için işaretlenir ve tahsilata dahil kalır.
- Geçerli satırların bir kısmı seçilerek fark sıfırlanmaz. Fazla ödeme görünen fişlerde tekrar yükleme, eksik satır ve iade kayıtlarını kontrol edin. Fark tek başına kasa açığını kanıtlamaz.
- **Fiş Mutabakatı** ve **Anomaliler** listelerinde varsayılan sınır 500, en yüksek sınır 2.000 satırdır. Bu sekmelerin özetleri getirilen satırları kapsar. Tam dönem tutarları için **Ciro Özeti** veya **Kasa Özeti** kullanın.
- Şube kullanıcıları yalnız kendi depolarına erişir. Tüm depolar için ilgili ekranın `all-warehouses` yetkisi veya yönetici erişimi gerekir.
- İki modül aynı ödeme sınıflandırmasını kullanır. Yöntem kimliği yoksa veya sıfırsa ve kod boş ya da `0` ise çek numarası bulunan ödeme hediye çeki sayılır. Çek numarası da eksikse ödeme tanımsız kalır. Mağaza kartına bağlı bir yöntem kimliği varsa kimlik önceliklidir.
- Yeni Kasa Analizleri satışı öncelikle UUID ile izler. Kasa Ciroları aynı gün, şube ve kasadaki fiş numarasını esas alır. Aynı numara farklı UUID'lerde tekrar ederse Yeni Kasa Analizleri'ndeki tekrarlı fiş uyarısını inceleyin.

## Kasa Ciroları ekranındaki özet

- Yeni kasa özetinde satış ve ödemeler tek sorguda okunur. Ayrı ödeme kimlikleri aynı tutarda olsa da korunur. 3.000 TL'lik bir fişte aynı kart yöntemiyle üç kez 1.000 TL ödendiyse o yöntemde bir fiş ve üç ödeme satırı görünür.
- `receiptGaps` şubenin fark bulunan yeni kasa fişlerini içerir. Her satırda tarih, kasa, fiş numarası, brüt satış, tahsilat ve fark bulunur. Toplam fark sıfır olsa da birbirini dengeleyen fişler incelenebilir. Eski kasa için yalnız toplam fark gösterilebilir.
- `netSalesTotal` brüt satıştan iade veya gider pusulası tutarı çıkarılarak hesaplanır. İade mutabakat farkından tekrar düşülmez. Yeni Kasa Analizleri seçilen satışlara bağlı iadeleri, Kasa Ciroları ise seçilen dönemde yapılan iadeleri gösterir.
- `paymentMethods` yeni kasanın ödeme yöntemi, tutar, tahsilat, ödeme satırı ve fiş sayılarını verir.
  Bir fiş iki farklı yöntemle ödenmişse her yöntemde bir kez sayılır. Bu sayıları toplamak müşteri sayısını vermez.
  Öncelik `payment_method_id` alanındadır. Ortak aracı kodundan tek başına sağlayıcı seçilmez.
  Online satış tahsilata bir kez girer. Ödemesiz satır tahsilata girmez.
- `missingBranches` yetki kapsamındaki görünür ve aktif 101–300 numaralı Mikro şubeleri içinde
  pozitif brüt cirosu olmayanları içerir. Yeni kasa seçilirse ayrıca Shopigo şube kaydı aranır.
- Yeni kasada indirim kartı için fişteki müşteri kodu `groups_data` tablosundaki müşteri grubuyla
  eşleşmelidir. Furpara için eski sistemin `2012` öneki ve en az 15 karakter aranır.
  Kart sayaçları fiş bazındadır. Birlik ve Premium ödeme yöntemleri ayrıca mağaza kartıdır.
- Yeni kasada `expenseNoteTotal` ve `expenseNoteCount` alanları işlem tarihinde `sale_refunds`
  tablosundaki silinmemiş iadeleri temsil eder. Bir gider pusulası düzenlendiğini kanıtlamaz.
  Eski kasada bu alanlar gider pusulasıdır. İki kaynak birlikteyken ekranda ortak başlık kullanılır.
- Yeni kasa hareketleri için tek gün `hourlyTotals`, birden fazla gün `dailyTotals` döner.
  Yalnızca satış bulunan dilimler gösterilir. Eski kasada ayrıntı günlük şube toplamıdır.
  Liste satırının döndürdüğü `shiftNo=0` ve `cashierCode=GUNLUK` ile çağrılır.
