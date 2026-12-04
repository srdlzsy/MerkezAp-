# Manav Kasa Siparis ve Sevk Akisi

Bu dokuman Depo 56 manav siparislerinin asamali gecis modelini ve aktif
production davranisini tanimlar.

## Aktif Asama

Aktif mod `CaseRequestReference` modudur.

```json
"GreenGrocerProductCases": {
  "Enabled": true,
  "WorkflowMode": "CaseRequestReference",
  "OrderLinkingEnabled": false,
  "RequireOrderUserManualApproval": false,
  "AuthDbProfileStorageEnabled": false,
  "AuthDbTrackingEnabled": false,
  "SourceWarehouseNo": 56,
  "DefaultOverDeliveryTolerancePercent": 20,
  "SevereOverDeliveryMultiplier": 1.5
}
```

Bu asamada girilen siparis miktari Mikro'ya degistirilmeden yazilir:

| Urun ana birimi | Kullanici girisi | Mikro siparis miktari | Sevkte anlami |
| --- | ---: | ---: | --- |
| `KG` manav urunu | `3` | `3` | Sube `3 kasa` istemistir |
| `ADET` urun | `3` | `3` | Sube `3 ADET` istemistir |

ADET urunleri kasa donusumu disindadir. Normal adet siparisi ve sevk miktari
olarak islenir, Mikro siparis satiri baglantisi korunur. Canli operasyonda
fiziksel cikis siparis kalanini asarsa manav akisi acikken sevk engellenmez;
kullanici acik bir fazla sevk uyarisi gorur.

## Siparis Akisi

1. Kullanici Depo 56 urununu secer.
2. KG manav kaleminde miktar alani `Kasa` olarak gosterilir.
3. Kullanici `3` girdiginde API Mikro'ya `3` yazar; KG tahmini yapmaz.
4. ADET kaleminde miktar alani normal `Miktar` olarak kalir. `3`, uc adettir.
5. Kullanici ortalama KG, katsayi veya manuel onayla karsilasma zorunda degildir.
6. Auth DB snapshot tablolarina bu mod nedeniyle yazma zorunlulugu yoktur.

## Siparisli Sevk Akisi

Siparis detayi okunurken API yalniz su kosullarin tamaminda
`greenGrocerRequest` dondurur:

- kaynak depo ayarlanan manav deposudur (`56`),
- stok model kodu `10`, `11`, `12` veya `23` tur,
- stok ana birimi `KG` dir,
- aktif mod `CaseRequestReference` tur.

Ornek:

```json
"greenGrocerRequest": {
  "mode": "CaseRequestReference",
  "requestedCaseCount": 3,
  "displayUnit": "Kasa",
  "isReferenceOnly": true
}
```

Terminal ve Angular bu bilgiyi `Sube talebi: 3 kasa` olarak gosterir. Depocu
uc fiziksel kasanin etiketini okutur. Mikro sevk miktari, etiketlerden gelen
gercek KG toplamidir. Siparisteki `3` degeri KG limiti olarak kullanilmaz.
Terminal siparis secildiginde kalemleri urun adina, ayni adlarda stok koduna
gore alfabetik siralar; bu yalniz ekran sirasidir ve evrak verisini degistirmez.

Bu modda KG manav sevk satiri Mikro siparis satirina baglanmaz. Bunun nedeni
siparis miktarinin kasa adedi, sevk miktarinin ise gercek KG olmasidir. ADET
satirlari normal birimle calistigi icin bagli kalir. Fiziksel ADET cikisi
siparis kalanini asarsa stok hareketine gercek sevk miktari yazilir; Mikro
siparis teslim miktari siparis toplaminda sinirlanarak satir kapatilir.

## Modlar ve Istemci Davranisi

Ana `Enabled=false` ise secili `WorkflowMode` ne olursa olsun etkin mod
`Disabled` kabul edilir. Bilinmeyen bir mod adi da guvenli bicimde kapali
sayilir.

| WorkflowMode | API davranisi | Angular ve terminal davranisi |
| --- | --- | --- |
| `Disabled` | Kasa cozumleme ve miktar donusumu yapmaz. Siparis ve sevk normal Mikro ana biriminde, normal siparis GUID'i ve kalan miktar kurallariyla calisir. | `Kasa` etiketi veya tahmini KG gostermez. KG, ADET ve diger birimler klasik siparis/sevk gibi kullanilir. |
| `CaseRequestReference` | Yalniz Depo 56, izinli model ve ana birimi `KG` olan kalemde girilen sayiyi Mikro'ya aynen yazar; siparis detayinda bunu kasa talebi referansi olarak dondurur. Sevkte gercek etiket KG'si yazilir ve KG talep satiri Mikro siparis miktarina baglanmaz. Izinli manav modelindeki ADET satiri bagli kalir; fiziksel fazla sevk stok hareketine tam yazilirken siparis teslimi siparis toplaminda kapanir. | Sipariste `3` girisi `3 kasa` diye gosterilir fakat Mikro'ya `3` yazilir. Sevkte depocu uc etiketi okutur; gercek KG toplanir. ADET urunde `3`, her zaman `3 ADET`tir. Siparisten fazla ADET sevkinde engel yerine acik uyari gosterilir. |
| `CaseToEstimatedQuantity` | KG urunde kasa sayisini profil/etiket ortalamasiyla tahmini KG'ye cevirip Mikro siparisine tahmini miktari yazar. KG siparis GUID'i sevkte referans olarak tasinir fakat Mikro teslim baglantisi kurulmaz. ADET urun donusturulmez ve normal Mikro siparis baglantisini korur. | Ortalama, tahmini KG ve guven bilgisi gosterilir. Dusuk guvende manuel onay yalniz `RequireOrderUserManualApproval=true` ise zorunludur. KG sevkte gercek etiket miktari kullanilir; ADET normal adet olarak ilerler. |
| `LinkedQuantity` | `CaseToEstimatedQuantity` donusumunu yapar. Ayrica `OrderLinkingEnabled=true` ise KG sevki Mikro siparis satirina baglar. ADET urun her zaman kendi ana biriminde ve siparis baglantili kalir. Manav modelinde fiziksel fazla sevk stok hareketine tam yazilir; teslim miktari siparis toplaminda kapanir. Bayrak kapaliysa KG donusumu calisir ama KG baglantisi kurulmaz. | Tahmini KG ile siparis olusturur. KG baglantisi etkinse kalan miktari ve teslim durumunu gosterir; fiziksel fazla sevkte engel yerine uyari verir. KG baglantisi kapaliysa referansli fakat baglantisiz sevk davranir; ADET baglantisi korunur. |

`OrderLinkingEnabled` yalniz `LinkedQuantity` modunda etkindir.
Mikro siparis baglantisi `AuthDbTrackingEnabled` ayarina bagli degildir.
Auth DB takibi kapali olsa da `LinkedQuantity + OrderLinkingEnabled=true`
durumunda `warehouseOrderLineGuid` korunur, sevk hareketi siparise baglanir ve
Mikro teslim miktari ilerler. Auth DB ayari yalniz ek snapshot, tolerans ve
raporlama izini yonetir.
`RequireOrderUserManualApproval`, profil saklama ve Auth DB takibi yalniz
miktar donusum modlarinda (`CaseToEstimatedQuantity` ve `LinkedQuantity`)
etkin capability olarak doner. Destek tablolari kullanilamasa bile ana Mikro
siparis/sevk yazimi durdurulmaz.

`greenGrocerReferenceOrderLineGuid`, Mikro siparis baglantisi degildir. Bu alan
istemci ile API arasinda hangi siparis satirindan gelindigini tasir. Kalici
referans ve sevk istatistigi ancak `AuthDbTrackingEnabled=true` iken Auth DB
snapshot/sevk kayitlarina yazilir. Mikro'daki gercek baglanti yalniz
`warehouseOrderLineGuid` uzerinden `sth_subesip_uid` ile kurulur.

## Capabilities Sozlesmesi

```http
GET /api/green-grocer/product-case-profiles/capabilities
```

Aktif asamada onemli alanlar:

```json
{
  "enabled": false,
  "workflowMode": "CaseRequestReference",
  "workflowEnabled": true,
  "quantityConversionEnabled": false,
  "orderLinkingEnabled": false,
  "authDbProfileStorageEnabled": false,
  "authDbTrackingEnabled": false,
  "sourceWarehouseNo": 56,
  "modelCodes": ["10", "11", "12", "23"]
}
```

`enabled` eski istemciler icin miktar donusum ozelligini ifade eder. Bu nedenle
referans modunda `false`, yeni `workflowEnabled` alani ise `true` doner. Boylece
eski terminal veya Angular surumu yanlislikla kasa sayisini KG'ye cevirmez.

## Auth DB Tablolari

Asagidaki tablolar silinmez; sonraki asamalar icin hazir tutulur:

- `green_grocer_product_case_profiles`
- `green_grocer_order_line_snapshots`
- `green_grocer_shipment_line_records`

Aktif ayarlarda profil saklama ve takip kapali oldugu icin bu tablolar siparis
ve sevk isleminin basarili olmasi icin zorunlu degildir. Bu degisiklik icin yeni
migration veya veri temizligi gerekmez.

## Yayin Sirasi ve Geriye Uyumluluk

1. API yayinlanir.
2. Angular ve terminal yayinlanir.
3. Eski istemciler `enabled=false` gordugu icin miktari donusturmeden calisir.
4. Yeni istemciler `workflowMode` ile KG kasa referansini gosterir.

Production ayari yayin ortaminda da yukaridaki degerlerle bulunmalidir. Ortam
degiskeni kullaniliyorsa anahtarlar `GreenGrocerProductCases__...` bicimindedir.

## Kabul Senaryolari

1. KG manav urununde `3` girilir: Mikro sipariste `3`, sevkte `3 kasa istendi`.
2. ADET urunde `3` girilir: Mikro sipariste ve sevkte `3 ADET`.
3. KG kalemde uc etiket okutulur: sevk gercek etiket KG toplami ile kaydolur.
4. KG kalemde istenenden fazla etiket okutulursa engel olmadan acik uyari gorulur.
5. ADET kalemde siparis kalanindan fazla fiziksel cikis varsa gercek adet sevke yazilir, uyari gosterilir ve siparis kendi miktarinda kapanir.
6. Auth DB takip tablolari kullanilamasa bile siparis ve sevk devam eder.
