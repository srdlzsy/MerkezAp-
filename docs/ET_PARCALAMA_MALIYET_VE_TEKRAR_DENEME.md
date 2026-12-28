# Et Parcalama: Maliyet ve Tekrar Deneme Kurallari

## Maliyet nasil belirlenir?

- Manuel kaynak maliyeti girilmisse o kullanilir. Girilmemisse mevcut son alis araligindaki en yeni normal alis hareketi esas alinir; iptal ve iade hareketleri alinmaz.
- Alis birim maliyeti, hareket tutarindan alti iskonto tutari dusulup miktara bolunerek hesaplanir. KDV/tutar kaynagi degistirilmez.
- Cikti satis fiyatinda liste `1`, ana birim `1`, pesin odeme plani `0` kullanilir. Once secili deponun fiyati, yoksa genel depo `0` fiyati secilir. Baska subenin fiyati alinmaz.
- Ayni kapsamdaki birden fazla fiyat icin en yeni guncelleme/olusturma tarihi, esitlikte kayit kimligi esas alinir.
- Mevcut NRV dagitimi korunur. Satis degeri yoksa miktar oranina gecilir. Kuruslar en buyuk kesirli paylardan baslayarak dagitilir; negatif satir olusmaz ve satir toplami kaynak maliyetine esit olur.

## Kayit ve tekrar deneme

1. Kaydetmede hesaplanan virman satirlari, kaynak maliyeti, satis fiyatlari ve kategori bilgileri mevcut kalici islem kaydinda saklanir. Onizleme kaydetmeye kadar guncel fiyatlari okuyabilir; mali plan istek rezerve edildiginde sabitlenir.
2. Ayni kullanici ve `ClientRequestId` ile tekrar gelindiginde ilk kayitli plan kullanilir. Guncel fiyat, stok veya sablon degisikligi eski tutarlari yeniden hesaplatmaz.
3. Ayni istek kimliginde miktar veya manuel fiyat gibi istek icerigi degistirilirse `409 / CLIENT_REQUEST_PAYLOAD_MISMATCH` doner. Duzeltme icin farkli kimlikle, mevcut kayit kontrol edilerek ilerlenir.
4. Yeni kimlikle ayni icerik tekrar gonderilirse mevcut alti saatlik tamamlanmis kayit korumasi devam eder. Gercekten ayri islemse mevcut `ForceCreateNew` davranisi korunur.
5. Tamamlanmis sonuc yeniden donulmeden Mikro satirlari dogrulanir. Kayitli tutar veya kategori degismisse `MIKRO_DOCUMENT_CONTENT_MISMATCH` doner; yeni virman yazilmaz.

## Kategori ve eski kayitlar

- Yeni et parcalama giris satirlarinda `MainMeat` / `ByProduct` bilgisi Mikro'nun mevcut `sth_HareketGrupKodu1` alaninda saklanir. Proje isareti `ET-PARCALAMA` olarak kalir.
- Detay ve rapor once sakli kategoriyi kullanir. Sablon veya urun adi degisse de yeni kayitlarin ana et/yan urun kilogramlari degismez.
- Kategorisi hic saklanmamis eski evraklar mevcut sablon/urun adi yedegiyle okunur. Gecmiste saklanmayan tercih geriye donuk uydurulmaz.
- Eski virman isteklerinde `Amount` alaninin bulunmamasi ile sifir olmasi ayni kabul edilir. Sifirdan farkli tutarlar kimlik kontrolunden cikarilmaz; diger modullerin istek kurallari degismez.
- Eski et parcalama kaydinda mali plan yoksa kayitli virman tutarlariyla durum okunur. Manuel satis fiyati tercihi dogrulanamiyorsa `409 / MEAT_BREAKDOWN_PREPARED_PLAN_MISSING` doner; kullanici yeni evrak acmadan mevcut virmani kontrol etmelidir.

## Yayin ve dogrulama

- Yeni tablo, kolon veya indeks gerekmez. Kalici plan mevcut AuthDB islem kaydindadir; kategori mevcut Mikro hareket alanindadir.
- Angular/terminal HTTP istek alanlari degismez. Istege ait kullanici ve depo yetki kontrolleri korunur.
- SQL Server testleri yalniz gecici test veritabaninda gercek virman yazar; canli veritabani verisine dokunmaz.

```powershell
$env:FURPA_RUN_LOCALDB_TESTS = 'true'
dotnet test tests/FurpaMerkezApi.Infrastructure.Tests/FurpaMerkezApi.Infrastructure.Tests.csproj --filter "FullyQualifiedName~MeatBreakdown|FullyQualifiedName~Virman|FullyQualifiedName~StockMovementRecoveryMatcher|FullyQualifiedName~MobileOfflineSync|FullyQualifiedName~OfflineCreateGuard"
```
