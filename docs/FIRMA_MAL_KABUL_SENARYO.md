# Firma Mal Kabul Senaryo

Bu dokuman firma mal kabul akisini, Mikro yazim kuralini, UI davranisini ve
AXATA manuel aktarim sinirlarini tek yerde anlatir.

Firma mal kabul tek endpoint ile calisir. Siparisli ve siparissiz mal kabul
ayri ekran veya ayri endpoint degildir; fark satir bazinda `orderGuid` dolu
olup olmamasina gore belirlenir.

## Kisa Ozet

- Firma mal kabul, tedarikciden gelen urun icin yeni stok giris hareketi yazar.
- Depo mal kabulden farklidir; depo mal kabul mevcut sevk hareketini kabul
  eder, firma mal kabul yeni `STOK_HAREKETLERI` satiri olusturur.
- Irsaliye/resmi gelen miktar `dispatchQuantity` alanidir.
- Fiili sayilan ve depoda kalacak net miktar `acceptedQuantity` alanidir.
- `quantity` eski uyumluluk alanidir. Yeni UI `dispatchQuantity` ve
  `acceptedQuantity` alanlarini ayri gondermelidir.
- `acceptedQuantity < dispatchQuantity` ise fark firma iadesidir.
- Varsayilan hedef davranis: fark icin otomatik firma iade evragi olusturulur,
  ama e-irsaliye otomatik gonderilmez.

## Model ve Kabul Deposu Kurali

Firma mal kabulde urun modeli ile kabul deposu birlikte kontrol edilir:

- Sube depolarinda yalniz `Model 99` urunler dogrudan firma mal kabul edilebilir.
- `Model 98` dahil `99` disindaki modeller subede normal firma mal kabul edilemez.
- Canli varsayilanda bu urunler fatura/irsaliye satir sayisini korumak icin
  belgeye eklenebilir; `dispatchQuantity` gelen miktar, `acceptedQuantity=0`
  olur ve miktarin tamami otomatik firma iadesine doner. Subede net stok etkisi
  sifirdir.
- Kaynak depolarda Mikro `DEPOLAR.dep_barkod_yazici_yolu` model haritasi
  gecerlidir. Bir model hangi kaynak depoya tanimliysa kabul o depoda yapilir.
- Urun once dogru kaynak depoya kabul edilir, sonra subeye depolar arasi sevk
  ile gonderilir.

Kontrol urun arama ve barkod cozumlemede kullaniciya erken bilgi verir. Kesin
kontrol create kaydinda, evrak numarasi ayrilmadan ve Mikro'ya hareket
yazilmadan once tekrar yapilir. Bu nedenle eski Angular veya Terminal istemcisi
kullanilsa bile hatali depo kaydi API tarafinda engellenir.

Runtime ayari:

```json
"CompanyReceivingRules": {
  "ModelWarehouseValidationMode": "Enforce",
  "BranchAllowedModelCodes": ["99"],
  "AllowRoutedProductsWithZeroAcceptance": true,
  "LegacyTerminalDecisionCompatibilityEnabled": true
}
```

`Enforce` kaydi engeller, `Warn` loglayip gecici olarak izin verir, `Disabled`
kontrolu kapatir. Canli varsayilan `Enforce` ve sube izin listesi yalniz `99`dur.
Bu ayar `Ayar Islemleri > API Ayarlari > Firma Mal Kabul Kurallari` ekranindan
restart gerektirmeden yonetilebilir.

Terminal 116 ve daha eski surumlerde yerel model kontrolunun runtime kararini
ezmemesi icin uyumluluk ayari varsayilan olarak aciktir. Bu istemcilere firma
mal kabul baglaminda `Depo Urunu` veya `Firma Urunu` seklinde tek operasyonel
kaynak gonderilir. Terminal 117'den itibaren istemci surum basligi yollar ve
karari dogrudan API alanlarindan alir.

`AllowRoutedProductsWithZeroAcceptance=false` yapilirsa kaynak depo urunleri
eski davranistaki gibi arama ve create asamasinda tamamen engellenir. Ayar acik
olsa bile `acceptedQuantity > 0` veya `autoCreateReturnForPartialAcceptance=false`
olan istek Mikro yazimi baslamadan reddedilir. Eski istemciler bu nedenle yanlis
bir net kabul hareketi olusturamaz.

Mikro uyumlu net stok kurali:

```text
irsaliye miktari = firma mal kabul girisi
fiili kabul      = depoda kalacak net miktar
iade farki       = irsaliye miktari - fiili kabul
net stok         = firma mal kabul - firma iade
```

Ornek:

```text
dispatchQuantity = 10
acceptedQuantity = 8
returnQuantity   = 2

Mikro yazimi:
  +10 firma mal kabul
  -2 firma iade

Net stok = 8
```

Kaynak depo urununun subede fatura eslestirme/tam iade ornegi:

```text
dispatchQuantity = 10
acceptedQuantity = 0
returnQuantity   = 10

Mikro yazimi:
  +10 firma mal kabul
  -10 firma iade

Net stok = 0
```

## Ana Endpointler

Liste:

```http
GET /api/mal-kabul-islemleri/firma-mal-kabulleri?WarehouseNo=110&StartDate=2026-04-01&EndDate=2026-04-30
```

Detay:

```http
GET /api/mal-kabul-islemleri/firma-mal-kabulleri/{seri}/{sira}?warehouseNo=110
```

E-irsaliye ETTN cozumleme:

```http
GET /api/mal-kabul-islemleri/firma-mal-kabulleri/e-irsaliye/ettn/{ettn}?warehouseNo=110
```

Mal kabul olusturma:

```http
POST /api/mal-kabul-islemleri/firma-mal-kabulleri
```

Alias:

```http
POST /api/mal-kabul-islemleri/mal-kabuller/firma
```

Offline status:

```http
GET /api/mal-kabul-islemleri/firma-mal-kabulleri/offline-sync/{clientRequestId}
```

Otomatik olusan firma iadesi icin manuel e-irsaliye gonderimi:

```http
POST /api/iade-islemleri/firma-iadeleri/{seri}/{sira}/e-irsaliye
```

## Yetkiler

```text
Liste  -> mal-kabul-islemleri.firma-mal-kabulleri.list
Detay  -> mal-kabul-islemleri.firma-mal-kabulleri.detail
Create -> mal-kabul-islemleri.firma-mal-kabulleri.create
Update -> mal-kabul-islemleri.firma-mal-kabulleri.update
```

Firma iadesi e-irsaliye gonderiminde mevcut iade detay yetkisi kullanilir:

```text
iade-islemleri.firma-iadeleri.detail
```

## Evrak No Kurali

Firma mal kabul create isteginde `documentSerie` ve `documentOrderNo` ayri ve
zorunludur. Backend bu alanlari `documentNo`, cari, depo veya prefix'ten uretmez.

Tam format:

```text
seri + 9 haneli sayisal sira
```

Tam format kurallari:

- Bosluk iceremez.
- Toplam uzunluk 10-29 karakter araliginda olmalidir.
- Son 9 karakter sadece rakam olmalidir.
- Son 9 karakterin sayisal degeri `0` olamaz; Mikro arayuzunde evrak bulunabilirligi icin sira `1` ve uzeri olmalidir.
- Son 9 karakterden once en az 1 karakterlik seri prefix olmalidir.
- Seri prefix en fazla 20 karakter olabilir.
- QR/e-belge lookup'u bu formati kesin olarak ayristirabiliyorsa response'ta
  `documentSerie` ve `documentOrderNo` alanlarini doldurur.
- Format kesin degilse iki alan `null` gelir; UI kullanicidan seri ve sirayi ayri ister.

Ornek:

```text
documentNo      = ST12026000002395
documentSerie   = ST12026
documentOrderNo = 2395
```

Gecerli ornekler:

```text
ST12026000002395
C682026000003472
FRM2026600059281
OY32026000000162
```

Otomatik ayristirilmayan ornekler:

```text
IRS-000123
IRS 000000123
000000123
```

E-belge/e-irsaliye yoksa UI birlesik belge no alani gostermez. Kullanici
`documentSerie` ve `documentOrderNo` alanlarini ayri girer. `documentSerie`
yalniz ASCII harf/rakam ve en fazla 20 karakter, `documentOrderNo` ise pozitif
integer olmalidir. Bu manuel akista `officialDocumentNo` gonderilmez; Mikro
`sth_belge_no` bos kalir ve response `documentNo` bos string doner.

Tekrar kontrolu:

- Ayni `documentSerie + documentOrderNo` kombinasyonu tum depolar genelinde yalnizca bir firma mal kabul evrakinda kullanilabilir. Baska depoda olusturulmus olsa bile ayni seri/sira ile yeni firma mal kabul kaydi reddedilir.
- Resmi belge no varsa ayni depoda ayni `officialDocumentNo` tekrar kullanilamaz.

## Firma Mal Kabul Icin E-Irsaliye ETTN Cozumleme

Tedarikcinin e-irsaliyesi varsa UI once QR/ETTN bilgisini cozumler. Bu adim
Mikro'ya mal kabul yazmaz; sadece create ekranini resmi e-irsaliye bilgileriyle
on doldurur.

Endpoint:

```http
GET /api/mal-kabul-islemleri/firma-mal-kabulleri/e-irsaliye/ettn/{ettn}?warehouseNo=110
```

Ornek:

```http
GET /api/mal-kabul-islemleri/firma-mal-kabulleri/e-irsaliye/ettn/3fd0e4f4-87a2-43f2-b5ca-f2a4fd778111?warehouseNo=110
```

Bu endpoint'in amaci:

- Uyumsoft gelen e-irsaliye kutusunda ETTN/UUID ile resmi irsaliyeyi bulmak.
- Gonderici firma bilgisine gore Mikro cari adaylarini dondurmek.
- E-irsaliye ust bilgilerini create header alanlarina aday yapmak.
- E-irsaliye kalemlerini ic stok kodlariyla eslestirip create satiri adaylari
  uretmek.

On dolum map'i:

```text
primaryCustomerSuggestion.customerCode -> request.customerCode
documentSerie                          -> request.documentSerie
documentOrderNo                        -> request.documentOrderNo
despatchNumber                         -> request.officialDocumentNo
actualDespatchDate ?? issueDate        -> request.movementDate
actualDespatchTime                     -> UI fiili sevk saati bilgisi
plaque                                 -> UI arac plakasi bilgisi
driverNameSurname                      -> UI sofor adi soyadi bilgisi
driverTckn                             -> UI sofor TCKN bilgisi
issueDate                              -> request.documentDate
ettn                                   -> UI referans bilgisi
notes                                  -> UI not paneli veya kisa description adayi
```

`despatchNumber` tam `seri + 9 haneli sira` formatindaysa lookup response'u
`documentSerie` ve `documentOrderNo` alanlarini kesin olarak doldurur. Format
uygun degilse tahmin yapilmaz; iki alan `null` gelir ve kullanici bunlari ayri
girer.

Cari secimi:

- `primaryCustomerSuggestion` doluysa UI bunu varsayilan cari olarak secebilir.
- `primaryCustomerSuggestion` bos ama `suggestedCustomers` doluysa kullaniciya
  cari secim listesi acilir.
- Hic cari adayi yoksa kullanici cariyi manuel secmelidir.
- Cari secilmeden create kaydi gonderilmemelidir.

Satir on dolumu:

```text
lines[].internalStockCode -> request.lines[].stockCode
lines[].quantity          -> request.lines[].dispatchQuantity
lines[].quantity          -> request.lines[].acceptedQuantity varsayilani
lines[].description       -> request.lines[].description
```

Kurallar:

- `isMatched = true` ve `canUseForGoodsAcceptance = true` olan satirlar create
  satirina tek tikla aktarilabilir.
- `isMatched = false` olan satirlar manuel stok eslestirme listesine dusmelidir.
- UI resmi e-irsaliye miktarini `dispatchQuantity` olarak korur.
- UI fiili sayimi `acceptedQuantity` alaninda kullaniciya duzelttirir.
- Normal durumda `acceptedQuantity = dispatchQuantity` onerilir.
- Kullanici eksik kabul girerse backend fark icin otomatik firma iade evragi
  olusturabilir.

Ornek ETTN cozumleme cevabindan create taslagi:

```json
{
  "clientRequestId": "d8d0f3d6-5c62-4c67-b6b7-0f5d76b81b6f",
  "customerCode": "120.01.03106",
  "movementDate": "2026-05-06",
  "documentDate": "2026-05-06",
  "documentSerie": "IRS2026",
  "documentOrderNo": 1234,
  "officialDocumentNo": "IRS2026000001234",
  "deliverer": "",
  "receiver": "",
  "description": "EIRS IRS2026000001234",
  "allowOrderOverReceiving": false,
  "autoCreateReturnForPartialAcceptance": true,
  "lines": [
    {
      "stockCode": "015792",
      "dispatchQuantity": 12,
      "acceptedQuantity": 12,
      "unitPrice": 0,
      "unitPointer": 1,
      "orderGuid": null,
      "description": "Kolili urun"
    }
  ]
}
```

Bu taslak kullanici tarafindan kontrol edilir. Kullanici fiili sayimda 12 yerine
10 kabul ederse UI sadece `acceptedQuantity` alanini 10 yapar; backend 12 mal
kabul ve 2 firma iade yazar.

E-irsaliye yoksa bu adim atlanir. UI cari secimiyle manuel create ekranini acar;
kullanici seri ve sirayi ayri girer, `officialDocumentNo` gonderilmez.

## Request Modeli

```json
{
  "clientRequestId": "d8d0f3d6-5c62-4c67-b6b7-0f5d76b81b6f",
  "customerCode": "32004621",
  "movementDate": "2026-04-20",
  "documentDate": "2026-04-20",
  "documentSerie": "ST12026",
  "documentOrderNo": 2395,
  "officialDocumentNo": "ST12026000002395",
  "deliverer": "Teslim Eden",
  "receiver": "Teslim Alan",
  "description": "",
  "allowOrderOverReceiving": false,
  "autoCreateReturnForPartialAcceptance": true,
  "lines": [
    {
      "stockCode": "015792",
      "dispatchQuantity": 10,
      "acceptedQuantity": 8,
      "unitPrice": 0,
      "unitPointer": 1,
      "lastConsumingDate": "2026-12-31",
      "orderGuid": "1bb2b4fe-b722-4e67-9d4b-050b6d87e800",
      "description": "",
      "partyCode": "",
      "lotNo": 0,
      "projectCode": "",
      "customerResponsibilityCenter": "",
      "productResponsibilityCenter": ""
    },
    {
      "stockCode": "018888",
      "dispatchQuantity": 3,
      "acceptedQuantity": 3,
      "unitPrice": 0,
      "unitPointer": 1,
      "lastConsumingDate": "2026-11-30",
      "orderGuid": null
    }
  ]
}
```

Alan notlari:

- `warehouseNo` body icinden alinmaz; JWT icindeki kullanici deposu kullanilir.
- `clientRequestId` teknik olarak opsiyoneldir, mobil offline guvenli retry icin
  pratikte zorunludur.
- `movementDate` bos ise bugun kullanilir.
- `documentDate` bos ise `movementDate` kullanilir.
- `documentDate`, `movementDate` degerinden once olamaz.
- `customerCode` zorunludur.
- `lines` bos olamaz.
- `stockCode` zorunludur.
- `dispatchQuantity` sifirdan buyuk olmalidir.
- `acceptedQuantity` sifir olabilir ama negatif olamaz.
- `acceptedQuantity`, `dispatchQuantity` degerinden buyuk olamaz.
- `unitPrice` negatif olamaz.
- `unitPointer` 1-255 araliginda olmalidir.
- `lotNo` negatif olamaz.

Eski uyumluluk:

```text
quantity
```

alani hala desteklenir. Yeni UI bu alani ana alan gibi kullanmamalidir.
Backend map kurali:

```text
dispatchQuantity = DispatchQuantity ?? Quantity ?? AcceptedQuantity ?? 0
acceptedQuantity = AcceptedQuantity ?? Quantity ?? dispatchQuantity
```

Bu yuzden yalnizca `quantity = 10` gonderilirse sistem bunu:

```text
dispatchQuantity = 10
acceptedQuantity = 10
```

olarak yorumlar ve iade farki olusmaz.

## Kismi Kabul ve Otomatik Iade

Mikro tarafinda kismi kabul farkindan otomatik iade irsaliyesi olusturma ayari
vardir:

```text
E_FATURA_TANIMLARI.efp_KismiKabulde_IadeIrs_Olussun
```

Backend tarafinda bu davranis request alanina modellenmistir:

```text
autoCreateReturnForPartialAcceptance
```

Varsayilan hedef deger:

```text
true
```

Kural:

```text
returnQuantity = dispatchQuantity - acceptedQuantity
```

Durumlar:

```text
returnQuantity <= 0
  -> returnStatus = Yok
  -> iade evragi olusmaz

returnQuantity > 0 ve autoCreateReturnForPartialAcceptance = true
  -> firma iade evragi otomatik olusur
  -> returnStatus = IadeOlusturuldu
  -> returnEDespatchStatus = GonderimBekliyor

returnQuantity > 0 ve autoCreateReturnForPartialAcceptance = false
  -> iade evragi otomatik olusmaz
  -> returnStatus = IadeBekliyor
  -> returnEDespatchStatus = Yok
```

Onemli:

```text
Otomatik firma iade evragi olusur.
E-irsaliye otomatik gonderilmez.
```

Kullanici iade evragini kontrol eder ve firma iade ekranindan kendisi
gonderir:

```http
POST /api/iade-islemleri/firma-iadeleri/{seri}/{sira}/e-irsaliye
```

Gonderim body modeli:

```json
{
  "plaque": "16ABC123",
  "driverNameSurname": "Ali Veli",
  "driverTckn": "12345678901"
}
```

Bu bilgiler mal kabul create ekraninda istenmez; kullanici e-irsaliye gonder
aksiyonuna bastiginda firma iade ekraninda alinmalidir.

## Mikro Hareket Yazimi

### Firma Mal Kabul Hareketi

Her kabul satiri icin `STOK_HAREKETLERI` tablosuna yeni giris hareketi yazilir.

Temel kolonlar:

```text
sth_evraktip       = 13
sth_tip            = 0
sth_cins           = 0
sth_normal_iade    = 0
sth_evrakno_seri   = request.documentSerie
sth_evrakno_sira   = request.documentOrderNo
sth_satirno        = hareket satir no
sth_belge_no       = officialDocumentNo; manuel kayitta bos
sth_belge_tarih    = documentDate
sth_tarih          = movementDate
sth_cari_kodu      = customerCode
sth_stok_kod       = stockCode
sth_miktar         = dispatchQuantity
sth_birim_pntr     = unitPointer
sth_tutar          = dispatchQuantity * unitPrice
sth_giris_depo_no  = kullanici deposu
sth_cikis_depo_no  = kullanici deposu
sth_sip_uid        = orderGuid varsa orderGuid, yoksa Guid.Empty
```

Operasyonel alanlar:

```text
sth_HareketGrupKodu1 = SKT, dd.MM.yyyy formatinda
sth_HareketGrupKodu2 = deliverer
sth_HareketGrupKodu3 = receiver
sth_aciklama         = satir description, yoksa fis description
sth_parti_kodu       = partyCode
sth_lot_no           = lotNo
sth_proje_kodu       = projectCode
sth_cari_srm_merkezi = customerResponsibilityCenter
sth_stok_srm_merkezi = productResponsibilityCenter
```

### Otomatik Firma Iade Hareketi

`acceptedQuantity < dispatchQuantity` ise ve otomatik iade aciksa ayni database
transaction icinde firma iade hareketi yazilir.

Temel kolonlar:

```text
sth_evraktip       = 1
sth_tip            = 1
sth_cins           = 0
sth_normal_iade    = 1
sth_evrakno_seri   = F{kullaniciDeposu}
sth_evrakno_sira   = siradaki firma iade evrak no
sth_satirno        = iade satir no
sth_belge_no       = bos
sth_belge_tarih    = documentDate
sth_tarih          = movementDate
sth_cari_kodu      = customerCode
sth_stok_kod       = stockCode
sth_miktar         = dispatchQuantity - acceptedQuantity
sth_birim_pntr     = unitPointer
sth_tutar          = returnQuantity * unitPrice
sth_giris_depo_no  = 0
sth_cikis_depo_no  = kullanici deposu
sth_sip_uid        = Guid.Empty
sth_aciklama       = AUTO IADE {malKabulSeri}/{malKabulSira} S{sourceLineNo}
```

Iade evragi sadece Mikro stok/cari hareketi olarak olusur. E-irsaliye
gonderimi otomatik tetiklenmez.

## Siparis Baglantisi

Satirda `orderGuid` doluysa backend ilgili `SIPARISLER` satirini bulur.

Kontroller:

```text
sip_tip         = 1
sip_cins        = 0
sip_depono      = kullanici deposu
sip_musteri_kod = customerCode
sip_stok_kod    = stockCode
sip_iptal       != true
sip_kapat_fl    != true
```

Kalan miktar:

```text
kalan = sip_miktar - sip_teslim_miktar
```

Siparise bagli normal kabulde:

```text
SIPARISLER.sip_teslim_miktar += dispatchQuantity
```

Yani 10 irsaliye, 8 fiili kabul senaryosunda siparis teslim miktari 10 artar;
net stok 8'e otomatik firma iadesiyle duser.

Ayni request icinde ayni `orderGuid` birden fazla satirda kullanilamaz.

## Siparis Kalanindan Fazla Kabul

`dispatchQuantity`, siparis kalanindan buyukse varsayilan olarak islem
engellenir:

```text
allowOrderOverReceiving = false
```

Sonuc:

```text
409 Conflict
```

Yetkili kullanici fazla kabule izin verirse:

```text
allowOrderOverReceiving = true
```

Backend satiri iki normal mal kabul hareketine boler:

```text
kalan kadar siparisli hareket
fazla kisim siparissiz order-overflow hareket
```

Siparis teslim miktari sadece kalan kadar artar. Fazla gelen kisim stok girisine
dahil olur ama siparisi tasirmaz.

## Response Modeli

Ornek response:

```json
{
  "documentSerie": "ST12026",
  "documentOrderNo": 2395,
  "movementDate": "2026-04-20T00:00:00",
  "documentDate": "2026-04-20T00:00:00",
  "documentNo": "ST12026000002395",
  "warehouseNo": 110,
  "customerCode": "32004621",
  "lineCount": 2,
  "totalReceivedQuantity": 13,
  "totalOrderLinkedQuantity": 10,
  "totalOrderlessQuantity": 3,
  "totalOrderOverReceivedQuantity": 0,
  "totalAmount": 0,
  "writeConnectionName": "MikroConnection",
  "totalDispatchQuantity": 13,
  "totalNetAcceptedQuantity": 11,
  "totalReturnedQuantity": 2,
  "autoCreatedReturnLineCount": 1,
  "autoCreatedReturnDocumentSerie": "F110",
  "autoCreatedReturnDocumentOrderNo": 4301,
  "returnEDespatchStatus": "GonderimBekliyor",
  "lines": [
    {
      "movementGuid": "9c2d1f41-6f91-4e70-8e50-53d1e4bc88b0",
      "sourceLineNo": 0,
      "movementLineNo": 0,
      "stockCode": "015792",
      "orderGuid": "1bb2b4fe-b722-4e67-9d4b-050b6d87e800",
      "isOrderLinked": true,
      "receivingMode": "order-linked",
      "requestedQuantity": 10,
      "acceptedQuantity": 10,
      "orderLinkedQuantity": 10,
      "orderlessQuantity": 0,
      "orderRemainingBefore": 10,
      "orderRemainingAfter": 0,
      "dispatchQuantity": 10,
      "physicalAcceptedQuantity": 8,
      "returnQuantity": 2,
      "returnStatus": "IadeOlusturuldu",
      "returnMovementGuid": "1d2c3f41-6f91-4e70-8e50-53d1e4bc88b0",
      "returnDocumentSerie": "F110",
      "returnDocumentOrderNo": 4301,
      "returnEDespatchStatus": "GonderimBekliyor"
    },
    {
      "movementGuid": "1fa42cb0-23e9-41a2-9b56-9a3fb9e2f111",
      "sourceLineNo": 1,
      "movementLineNo": 1,
      "stockCode": "018888",
      "orderGuid": null,
      "isOrderLinked": false,
      "receivingMode": "orderless",
      "requestedQuantity": 3,
      "acceptedQuantity": 3,
      "orderLinkedQuantity": 0,
      "orderlessQuantity": 3,
      "orderRemainingBefore": 0,
      "orderRemainingAfter": 0,
      "dispatchQuantity": 3,
      "physicalAcceptedQuantity": 3,
      "returnQuantity": 0,
      "returnStatus": "Yok",
      "returnMovementGuid": null,
      "returnDocumentSerie": null,
      "returnDocumentOrderNo": null,
      "returnEDespatchStatus": "Yok"
    }
  ]
}
```

Alan anlamlari:

- `lineCount`: olusan normal firma mal kabul hareket sayisi.
- `totalReceivedQuantity`: Mikro'ya yazilan mal kabul giris miktari toplamidir.
- `totalDispatchQuantity`: `totalReceivedQuantity` ile ayni anlamdadir; UI icin
  resmi/irsaliye toplamidir.
- `totalNetAcceptedQuantity`: fiili kabul toplamidir; net kabul/stokta kalacak
  miktar icin kullanilir.
- `totalReturnedQuantity`: iade farki toplamidir.
- `autoCreatedReturnLineCount`: otomatik olusan firma iade hareket satir sayisi.
- `autoCreatedReturnDocumentSerie` ve `autoCreatedReturnDocumentOrderNo`:
  otomatik olusan iade evragi linki icin kullanilir.
- `returnEDespatchStatus = GonderimBekliyor`: e-irsaliye gonderildi anlamina
  gelmez; kullanici gonderimi bekliyor demektir.

Satir alanlarinda dikkat:

- `requestedQuantity`: kaynak satirdaki resmi/irsaliye miktari.
- `acceptedQuantity`: olusan mal kabul hareket miktari. Kismi kabulde bu alan
  fiili kabul degil, Mikro'ya yazilan mal kabul miktaridir.
- `physicalAcceptedQuantity`: fiili/net kabul miktari.
- `dispatchQuantity`: resmi/irsaliye miktari.
- `returnQuantity`: iade edilmesi gereken fark.
- `returnStatus`: `Yok`, `IadeOlusturuldu` veya `IadeBekliyor`.

## Offline Retry Kurali

Mobil offline akista her taslak icin tek bir `clientRequestId` uretilmelidir.

Kurallar:

- Ayni taslak tekrar gonderiliyorsa ayni `clientRequestId` kullanilir.
- Taslak icerigi degistiyse yeni `clientRequestId` uretilir.
- Ayni `clientRequestId` ve ayni payload tekrar gelirse backend ayni sonucu
  dondurmeye calisir.
- Ayni `clientRequestId` ile farkli payload gelirse `409 Conflict` doner.
- Ayni `clientRequestId` halen isleniyorsa `409 Conflict` doner.
- POST cevabi cihaza ulasmadiysa UI once ayni request'i tekrar dener, sonra
  gerekirse offline status endpoint'ini cagirir.

Status endpoint:

```http
GET /api/mal-kabul-islemleri/firma-mal-kabulleri/offline-sync/{clientRequestId}
```

## UI Akisi

Ana ekran:

- Tarih araligi ve depo filtresiyle yapilmis firma mal kabul fisleri listelenir.
- Liste tarih araligi `documentDate` uzerinden calisir; Mikro karsiligi `STOK_HAREKETLERI.sth_belge_tarih` kolonudur. `movementCreateDate` sadece bilgi alanidir.
- Liste create kaynagi degildir; gecmis fisleri gosterir.
- Kullanici mevcut fisi acarsa detay endpoint'i salt okunur detay icin
  kullanilir.

Yeni mal kabul:

- Kullanici `Yeni Mal Kabul` aksiyonuna basar.
- Kullanici tedarikci e-irsaliyesinin QR/ETTN bilgisini okutursa once
  `Firma Mal Kabul Icin E-Irsaliye ETTN Cozumleme` akisi calisir.
- ETTN cozumleme basarili olursa UI create ekraninin ust bilgilerini
  `primaryCustomerSuggestion`, `despatchNumber`, `issueDate` ve
  `actualDespatchDate` alanlarindan on doldurur.
- ETTN cozumlemede stok eslesmesi bulunan satirlar create satirina aktarilabilir.
- Stok eslesmesi bulunmayan e-irsaliye satirlari manuel eslestirme listesine
  dusmelidir.
- E-irsaliye yoksa veya kullanici ETTN okutmayacaksa UI manuel akisa devam eder.
- Manuel akista cari secimi zorunludur.
- Cari secilmeden satir kaydetme ve `Siparis Bagla` pasif olmalidir.
- UI her kayitta ayri `documentSerie` ve `documentOrderNo` alanlarini zorunlu tutar.
- QR lookup bu alanlari kesin cozerse otomatik doldurur; cozemiyorsa kullanici ayri girer.
- E-belge/e-irsaliye yoksa `officialDocumentNo` gonderilmez ve Mikro belge no bos kalir.
- UI detay gecisinde response `documentSerie` ve `documentOrderNo` alanlarini esas alir.
- UI yeni taslakta `clientRequestId` uretip saklamalidir.

Satir girisi:

- UI resmi/irsaliye miktarini `dispatchQuantity` alaninda tutar.
- UI fiili sayilan miktari `acceptedQuantity` alaninda tutar.
- Normal durumda iki alan esit onerilir.
- Eksik kabul varsa UI farki anlik gosterir:

```text
returnQuantity = dispatchQuantity - acceptedQuantity
```

- `acceptedQuantity > dispatchQuantity` UI tarafinda engellenmelidir.
- Otomatik iade varsayilan acik gonderilir:

```json
{
  "autoCreateReturnForPartialAcceptance": true
}
```

Kayit sonrasi:

- UI olusan mal kabul evragi icin `documentSerie` + `documentOrderNo` ile detay
  ekranina gecebilir veya listeyi yenileyebilir.
- `autoCreatedReturnLineCount > 0` ise UI firma iade linkini gostermelidir.
- Iade linki:

```text
autoCreatedReturnDocumentSerie + autoCreatedReturnDocumentOrderNo
```

- Durum `GonderimBekliyor` olarak gosterilir.
- UI e-irsaliye gonderimini otomatik tetiklemez.
- Kullanici iade evragindan manuel e-irsaliye gonderir.

## Siparis Bagla Akisi

Kullanici `Siparis Bagla` dediginde UI secili cariye ait acik verilen firma
siparislerini ister.

Onerilen liste istegi:

```http
GET /api/siparis-islemleri/verilen-firma-siparisleri?WarehouseNo=110&StartDate=2026-04-01&EndDate=2026-04-30&CustomerCode=32004621&OnlyOpen=true
```

Filtreler:

- `CustomerCode`: secili carinin siparislerini getirir.
- `OnlyOpen=true`: teslim miktari siparis miktarindan az olan siparisleri getirir.

Liste ornegi:

```json
{
  "documentSerie": "F110",
  "documentOrderNo": 2841,
  "customerCode": "32004621",
  "totalQuantity": 50,
  "totalDeliveredQuantity": 32,
  "totalRemainingQuantity": 18,
  "isClosed": false
}
```

Kullanici siparis sectiginde detay:

```http
GET /api/siparis-islemleri/verilen-firma-siparisleri/F110/2841?warehouseNo=110
```

Detay satirlarinda `orderGuid` doner. Mal kabul satirini siparise baglamak icin
stok kodu degil, bu `orderGuid` kullanilir.

```json
{
  "lineNo": 0,
  "stockCode": "015792",
  "quantity": 10,
  "deliveredQuantity": 4,
  "remainingQuantity": 6,
  "orderGuid": "1bb2b4fe-b722-4e67-9d4b-050b6d87e800"
}
```

Siparis baglamak zorunlu degildir. Ayni fis icinde siparisli ve siparissiz
satirlar birlikte gidebilir.

## Senaryolar

### Senaryo 1: Siparissiz Tam Kabul

Input:

```text
stockCode = 018888
dispatchQuantity = 3
acceptedQuantity = 3
orderGuid = null
```

Sonuc:

```text
Firma mal kabul:
  sth_miktar = 3
  sth_sip_uid = Guid.Empty

Firma iade:
  olusmaz

Siparis:
  dokunulmaz
```

### Senaryo 2: Siparisli Tam Kabul

Siparis:

```text
sip_miktar = 10
sip_teslim_miktar = 0
kalan = 10
```

Input:

```text
dispatchQuantity = 10
acceptedQuantity = 10
orderGuid = sip_Guid
```

Sonuc:

```text
Firma mal kabul:
  sth_miktar = 10
  sth_sip_uid = sip_Guid

Firma iade:
  olusmaz

Siparis:
  sip_teslim_miktar = 10
```

### Senaryo 3: Siparisli Kismi Teslim, Fark Yok

Siparis:

```text
sip_miktar = 10
sip_teslim_miktar = 0
kalan = 10
```

Input:

```text
dispatchQuantity = 6
acceptedQuantity = 6
orderGuid = sip_Guid
```

Sonuc:

```text
Firma mal kabul:
  sth_miktar = 6
  sth_sip_uid = sip_Guid

Firma iade:
  olusmaz

Siparis:
  sip_teslim_miktar = 6
  kalan = 4
```

### Senaryo 4: Irsaliye 10, Fiili Kabul 8

Input:

```text
dispatchQuantity = 10
acceptedQuantity = 8
autoCreateReturnForPartialAcceptance = true
```

Hesap:

```text
returnQuantity = 10 - 8 = 2
```

Sonuc:

```text
Firma mal kabul:
  sth_evraktip = 13
  sth_tip = 0
  sth_normal_iade = 0
  sth_miktar = 10

Firma iade:
  sth_evraktip = 1
  sth_tip = 1
  sth_normal_iade = 1
  sth_miktar = 2

Net stok = 8
returnStatus = IadeOlusturuldu
returnEDespatchStatus = GonderimBekliyor
```

Kullanici daha sonra firma iade evragindan e-irsaliye gonderir.

### Senaryo 5: Irsaliye 10, Fiili Kabul 8, Otomatik Iade Kapali

Input:

```text
dispatchQuantity = 10
acceptedQuantity = 8
autoCreateReturnForPartialAcceptance = false
```

Sonuc:

```text
Firma mal kabul:
  sth_miktar = 10

Firma iade:
  olusmaz

Net stok = 10
returnQuantity = 2
returnStatus = IadeBekliyor
returnEDespatchStatus = Yok
```

Bu durumda UI farki kaybettirmemeli; kullaniciyi manuel firma iade cozumune
yonlendirmelidir.

### Senaryo 6: Siparis Kalanindan Fazla Kabul, Izin Yok

Siparis:

```text
sip_miktar = 10
sip_teslim_miktar = 4
kalan = 6
```

Input:

```text
dispatchQuantity = 8
acceptedQuantity = 8
allowOrderOverReceiving = false
```

Sonuc:

```text
409 Conflict
```

### Senaryo 7: Siparis Kalanindan Fazla Kabul, Izin Var

Siparis:

```text
sip_miktar = 10
sip_teslim_miktar = 4
kalan = 6
```

Input:

```text
dispatchQuantity = 8
acceptedQuantity = 8
allowOrderOverReceiving = true
```

Sonuc:

```text
1. hareket:
  receivingMode = order-linked
  sth_miktar = 6
  sth_sip_uid = sip_Guid

2. hareket:
  receivingMode = order-overflow
  sth_miktar = 2
  sth_sip_uid = Guid.Empty

Siparis:
  sip_teslim_miktar = 10
```

Fazla gelen 2 adet stok girisine dahil olur ama siparisi tasirmaz.

## AXATA Notlari

AXATA manuel aktariminda iki farkli firma mal kabul yolu vardir.

### AXATA Native Inbound ATF

Endpoint:

```http
POST /api/integrations/axata-sync/manual/axata/inbound-atf/company-receivings
```

Batch:

```http
POST /api/integrations/axata-sync/manual/axata/inbound-atf/company-receivings/batch
```

Bu endpoint AXATA-native body kullanir. Satir modelinde sadece `quantity` vardir;
satir bazli fiili kabul miktari yoktur.

Backend map:

```text
dispatchQuantity = quantity
acceptedQuantity = quantity
autoCreateReturnForPartialAcceptance = true
```

Sonuc:

```text
quantity tek basina fark/iade olusturmaz.
```

Kismi kabul gerekiyorsa bu endpoint yerine manuel incoming endpoint'i
kullanilmalidir.

AXATA inbound ATF akisi da `DocumentSerie` ve `DocumentOrderNo` alanlarini
zorunlu alir. `InvoiceNo` varsa yalniz resmi belge no olarak yazilir;
`AxataOrderNo` seri, sira veya Mikro belge no uretmek icin kullanilmaz.

### Manuel Incoming Company Receiving

Endpoint:

```http
POST /api/integrations/axata-sync/manual/incoming/company-receivings
```

Batch:

```http
POST /api/integrations/axata-sync/manual/incoming/company-receivings/batch
```

Bu endpoint `CreateCompanyReceivingHttpRequest` ile ayni body modelini kullanir.
Bu yuzden kismi kabul icin dogru endpoint budur:

```json
{
  "customerCode": "32004621",
  "movementDate": "2026-04-20",
  "documentDate": "2026-04-20",
  "documentSerie": "ST12026",
  "documentOrderNo": 2395,
  "officialDocumentNo": "ST12026000002395",
  "allowOrderOverReceiving": false,
  "autoCreateReturnForPartialAcceptance": true,
  "lines": [
    {
      "stockCode": "015792",
      "dispatchQuantity": 10,
      "acceptedQuantity": 8,
      "unitPrice": 0,
      "unitPointer": 1,
      "orderGuid": null
    }
  ]
}
```

Bu cagrida 10 mal kabul, 2 firma iade olusur. E-irsaliye gonderimi yine
kullanici aksiyonudur.

## Hata Durumlari

Yaygin hata durumlari:

- `400 Bad Request`: validation hatasi.
- `401 Unauthorized`: token yok veya gecersiz.
- `403 Forbidden`: yetki yok.
- `404 Not Found`: cari veya siparis satiri bulunamadi.
- `409 Conflict`: belge zaten var, siparis kalanindan fazla kabul engellendi,
  offline `clientRequestId` cakisiyor veya request halen isleniyor.

Onemli validation mesajlari:

```text
Line dispatch quantity must be greater than zero.
Line accepted quantity can not be negative.
Line accepted quantity can not be greater than dispatch quantity.
Receiving quantity is greater than remaining order quantity.
```

## UI Kontrol Listesi

- Cari secilmeden `Siparis Bagla` pasif.
- `documentSerie` ve `documentOrderNo` ayri ve zorunlu alanlardir.
- Birlesik manuel belge no ve prefix girişi yoktur.
- E-belge/e-irsaliye yoksa `officialDocumentNo` gonderilmez; `sth_belge_no` bos kalir.
- Yeni UI `quantity` yerine `dispatchQuantity` ve `acceptedQuantity` gonderir.
- `acceptedQuantity > dispatchQuantity` engellenir.
- Eksik kabulde fark gosterilir.
- `autoCreateReturnForPartialAcceptance` varsayilan `true`.
- Otomatik iade olusursa iade evragi linki/statusu gosterilir.
- `GonderimBekliyor`, e-irsaliye gonderildi anlamina gelmez.
- UI e-irsaliye gonderimini otomatik yapmaz.
- Kullanici firma iade evragindan manuel e-irsaliye gonderir.
- Offline taslakta ayni islem icin ayni `clientRequestId` korunur.

## Satin Alma Fiyat Yapisi

Firma siparisi ve firma mal kabul kaydinda `unitPrice`, eski istemcilerle
uyumluluk ve ekranda net alis fiyatini gostermek icin korunur. Mikro'ya yazilan
mali yapi ise istemcinin bu tek alanina guvenmez.

API, kayittan once hareket/siparis tarihine gore su anahtarla aktif satin alma
sartini yeniden cozer:

```text
cari + stok + depo + islem tarihi
```

Depoya ozel sart genel depo sartindan once gelir. Iptal edilmis, baslangic tarihi
gelmemis veya bitmis sart kullanilmaz. Siparisli kabulde oncelik mevcut Mikro
siparis satirinin mali yapisidir. Eski siparis satiri net fiyata indirgenmis ve
iskonto alanlari bos birakilmis ise, ayni tarihteki satin alma sarti ile mali
kirilim yeniden kurulur.

Mikro kaydinda:

- `sth_tutar` / `sip_tutar`: brut tutar,
- `sth_iskonto1..6` / `sip_iskonto_1..6`: iskonto tutarlari,
- `sth_masraf1..4` / `sip_masraf_1..4`: masraf tutarlari,
- `sth_vergi_pntr` / `sip_vergi_pntr`: `sto_toptan_vergi`,
- `sth_vergi` / `sip_vergi`: iskonto ve masraf sonrasi matrah KDV'si

olarak yazilir. Otomatik kismi kabul iadesi, kabul satiriyla ayni finansal anlik
goruntuyu kullanir. `PurchaseFinancial` bilgisi offline istek govdesinde de
saklandigi icin yeniden deneme ve read-back kontrolu ayni hesapla calisir.

Bu degisiklik eski Mikro hareketlerini otomatik olarak degistirmez. Gecmis
evraklar ayri bir kontrollu duzeltme calismasinin konusudur.
