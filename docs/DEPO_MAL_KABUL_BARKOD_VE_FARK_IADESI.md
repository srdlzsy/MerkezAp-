# Depo Mal Kabul: Barkodlu Kontrol ve Fark Iadesi

## Is Kurali

Normal depo sevkinde resmi sevk miktari tam olarak girer. Kullanici magazada kalacak kabul miktarini girer. Angular'da mevcut manuel miktar girisi ve ekran duzeni korunur; barkodlu kontrol terminale ozeldir. Sevk miktari ile kabul miktari arasindaki eksik fark icin ayri depo iadesi olusur.

| Sevk | Kabul | Depo iadesi | Magazada net |
| ---: | ---: | ---: | ---: |
| 10 | 10 | Yok | 10 |
| 10 | 8 | 2 | 8 |
| 10 | 0 | 10 | 0 |

Bu uygulamada fark iadesi fiziksel bir urunun ikinci kez teslim edilecegi anlami tasimaz; mevcut tam girisi dengeleyen depo stok hareketidir. Sevkin resmi `sth_miktar` degeri degismez. `sth_FormulMiktar` onaylanan kabul miktaridir.

## Angular Akisi

Mevcut sevk secimi, kalem listesi ve miktar alanlari korunur. Miktarlar eskisi gibi sevk miktariyla hazir gelir. Kullanici farkli miktarlari duzeltir; eksik varsa fark iadesini onaylar. Normal sevkte `createDifferenceReturn=true` gonderilir. Barkod okutma, satir bazli okutma onayi veya yeni sayim filtreleri Angular'a eklenmez. Kabul tamamlanip iade beklerse ilk istek taslakta korunur; miktar degistirmeden tekrar denenir. Fark raporundaki durum ve yeniden deneme butonu mevcut listeye eklenir.

## Terminal Akisi

1. Bekleyen sevk secilir. Kabul miktarlari bos ve satirlar bekliyor durumundadir.
2. Terminal yalnız seçilen sevkteki ürünleri gösterir. Girilen kod evraktaki bir stok koduyla tam eşleşirse ve barkod servisi farklı bir ürün bulursa veya ürün bulamazsa terminal kullanıcıdan ürünü doğrulamasını ister. İki ürün de evraktaysa doğru satırı seçin. Bağlantı hatasında yeniden okutun.
3. İlk doğrulamada terminal sevk ve iade satırları için evrak miktarını önerir. Fiziksel sayımı kontrol edip gerekirse miktarı düzeltin ve onaylayın. Tekrar okutmak miktarı artırmaz ve elle girilen sayımı değiştirmez.
4. Ayni stok birden cok satirdaysa parti/lot ve satir kimligiyle secilir. Barkod birimi farkliysa otomatik miktar cevirisi yapilmaz.
5. Her satir acikca onaylanmalidir. Bos satir sifir sayilmaz; sifir kabul ayri bir onaydir.
6. Eksik fark varsa gonderimden once urun, miktar ve olusacak depo iadesi ozetlenir; kullanici ayrica onaylar. Satirdaki miktar onayi bu son onayin yerine gecmez. Kabulden sonra fark satirlari tek depo iade evragina aktarilir.
7. Yerel taslak kullanici, depo ve evrak kapsaminda saklanir. Miktar degisirse onceki satir onayi gecersizlesir.
8. Terminal gönderilmemiş taslağı açarken evrakı sunucudan yeniden okur. E-irsaliye sonradan kesildiyse kabul ekranında **Durumu Yenile** simgesine dokunun. Satırlar aynıysa miktarlar ve onaylar korunur. Bağlantı kurulamazsa, sevk satırları değişirse veya evrak artık bekleyenlerde yoksa taslak korunur ve kabul durdurulur.
9. Gönderim sonucu belirsizse veya fark iadesi bekliyorsa ilk istek korunur. Yeni kabul başlatmayın. Ekrandaki aynı isteği tekrar deneme veya fark raporunu inceleme adımını izleyin.

Gelen depo iadelerinde yeniden fark iadesi uretimi yapilmaz. Bu belgelerde mevcut fark kaydi davranisi korunur. Otomatik iade modunda kabul miktari sevk miktarini asamaz; fazla icin ayri sevk gerekir. Ana birim disindaki kaynak sevk satirlari otomatik iadeye alinmadan once birim donusumu kontrolu gerektirir; belirsiz miktar sessizce ana birime cevrilmez.

## 50 Depoya Ozel Siparis

Ornek: 50'den 120'ye 10 adet sevk, 8 adet kabul:

- Asil sevk 10 adet olarak kabul edilir.
- 120'den 50'ye 2 adet depo iadesi olusur.
- Mevcut `CreateWarehouseReturnUseCase`, 50'ye giris ve 120'den cikis yonunde 2 adetlik `DEPOLAR_ARASI_SIPARISLER` satirlarini olusturur.
- Iade hareketi siparis satirina `STOK_HAREKETLERI_EK` ile baglanir. Kaynak parti/lot korunur.
- Merkezdeki kabul ve AXATA sureci mevcut kurallariyla devam eder. Iade evraginin olusmasi merkezin kabul ettigi veya e-irsaliyenin gonderildigi anlamina gelmez.

Gerekli mevcut ayar: `Axata:WarehouseOrderAutomation` altinda `Enabled=true`, `WarehouseNos=[50]`, `CreateForWarehouseReturns=true`. Bu ayar 50 hedefli fark iadesi icin kapaliysa kabulden once kontrol edilir. Baska hedef depolar icin mevcut otomasyon kapsami degistirilmez.

## API Sozlesmesi ve Geriye Uyumluluk

`POST /api/mal-kabul-islemleri/depo-mal-kabulleri/{seri}/{sira}/kabul`

```json
{
  "warehouseNo": 120,
  "allowDiscrepancy": true,
  "createDifferenceReturn": true,
  "lines": [
    { "movementGuid": "8d4a5a77-1b3f-4f2a-93a1-b90a1b7d3c11", "receivedQuantity": 8 }
  ]
}
```

- `createDifferenceReturn` gonderilmezse varsayilan `false`: eski terminal/API istemcileri mevcut fark kaydi davranisiyla calisir.
- Yeni Angular ve terminal normal sevkte bu alani `true` gonderir. Kabul yetkisi mevcut `.update` yetkisidir. Bu, kullaniciya genel depo iadesi olusturma yetkisi kazandirmaz.
- Fark yoksa iade veya siparis olusmaz.
- Iade tamamlanirsa `differenceResolutionStatus=return-created` ve `differenceReturn={status:"completed",documentSerie,documentOrderNo}` doner.
- Kabul tamamlanip iade tamamlanamazsa HTTP 200 icinde `differenceResolutionStatus=return-pending` ve `differenceReturn={status:"pending",message}` doner. Istemci bunu tam basari sayamaz; taslagi kapatmaz.

Kalan adimi yeniden denemek icin:

`POST /api/mal-kabul-islemleri/depo-mal-kabulleri/{seri}/{sira}/fark-iadesi/yeniden-dene?warehouseNo=120`

Bu endpoint `.update` yetkisi ve hedef depo kapsami ister. Miktarlari istemciden almaz; sunucuda kayitli ilk istegi kullanir. Fark raporunda `differenceResolutionStatus`, `returnDocumentSerie`, `returnDocumentOrderNo` alanlari acik, bekleyen ve iadeyle kapanan farklari ayirir. Angular ve terminalde yetkili alici depo kullanicisi bekleyen farki rapordan yeniden deneyebilir; ayni evrakin birden cok fark satiri olmasi paralel yeniden denemeye izin vermez.

## Guvenli Tekrar Deneme

- Yeni tablo veya migration eklenmedi. Belgeye ozel sabit islem kimligiyle mevcut `mobile_offline_sync_requests` tablosunda hazirlanan iade saklanir.
- Hazirlanan istek kabul yazilmadan once kaydedilir; iade miktari, tarih, istek kimligi ve ilk kullanici tekrar denemelerde degismez.
- Ilk gonderimde kesin dogrulama reddi (400/422) alinmissa kullanici miktari duzeltebilir. Ag hatasi, zaman asimi, sunucu hatasi veya kabul edilip iadesi bekleyen islemde ilk miktarlar kilitli kalir. Daha once sonucu belirsiz kalan bir istegin tekrarinda gelen dogrulama hatasi kilidi kaldirmaz. Genel 409 cevabi tek basina duzeltme izni sayilmaz.
- Belge kilidi kabul ve fark kapatma boyunca tutulur. Ayni belge farkli kullanicidan tekrar gelse bile ayni kalici plan kullanilir.
- Iade mevcut guvenli yazma servisiyle olusur; belirsiz sonuc yeni evrak kesilerek gecistirilmez. Gerekirse mevcut guvenli yazma incelemesi gerekir.
- Fark kapatma kaydi salt-okuma safe-write worker'ina yeni bir yazma isi olarak verilmez; yeniden deneme ilgili kabul endpointinden yapilir.
- Daha once kabul edilmis, bu yeni akisla baslatilmamis eski belgeye otomatik iade uretimi reddedilir. Eski belgeler elle duzeltilmis olabilir.
- Bekleyen fark icin ayrica elle iade kesilmemelidir. Tamamlanan fark iadesini daha sonra elle silmek/degistirmek yerine kontrollu inceleme yapilmalidir.
