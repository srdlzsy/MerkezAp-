# Yeni Kasa Analizleri

Kasa İşlemleri → Yeni Kasa Analizleri ekranı Shopigo'daki tamamlanmış satışları inceler. Satış, tahsilat ve iade kayıtlarını değiştirmez.

## Promosyon analizi

**Promosyon Analizi** sekmesinde tarih ve şube seçin. Kampanya numarasıyla sonuçları daraltabilirsiniz. **Fişleri gör** aynı kampanya, şube ve uygulanan filtrelerle Fiş Mutabakatı ekranını açar. Fiş listesi seçili limitle sınırlıdır.

Rapor, Shopigo fiş başlığında kampanya numarası bulunan tamamlanmış ve silinmemiş satışları toplar. Brüt sepet, fiş indirimi ve indirim sonrası sepet toplamı tüm fişe aittir. Yalnız ürün satırına kaydedilen promosyonlar bu rapora dahil olmaz. İadeler ayrıca incelenir. Kurallar için [Shopigo promosyon yönetimine](SHOPIGO_PROMOSYON_YONETIMI.md) bakın.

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
- Ayrı **Kasa Ciroları** modülü ödeme satırı seçimi için farklı kurallar kullanır. Tekrarlanan ödemelerde iki raporun sonuçları farklı olabilir.

## Kasa Ciroları ekranındaki özet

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
