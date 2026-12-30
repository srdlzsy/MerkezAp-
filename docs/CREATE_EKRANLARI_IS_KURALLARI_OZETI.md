# Create Ekranlari - Kisa Is Kurallari

Bu not, kullanicinin **Yeni / Kaydet** ile baslattigi operasyonel kayitlari ozetler.
Ekrandaki erken uyari yardimcidir; kesin kontrol API'de kayittan hemen once yapilir.
Yetki, kullaniciya bagli depo ve canli API ayarlari sonucu degistirebilir.

## Ortak kurallar

- Kayit yetkisi ve islem deposu sunucuda kontrol edilir. Bir baskasinin deposu body'de gonderilerek secilemez.
- Evrakli islemlerde bos satir, bos stok kodu, gecersiz tarih/miktar ve uygun olmayan birim reddedilir. Limitler isleme gore degisir.
- Mikro'ya yazilan belgelerde ayni belge veya ayni `clientRequestId` ikinci kez yazilmaz. Sonuc belirsizse yeni evrak acmak yerine mevcut istegin durumu kontrol edilir.
- `Kaydet` sonrasi belirsiz hata, kesin basarisizlik demek degildir. Formu ve istek kimligini koruyup durumu dogrulamak gerekir.
- Urun aramasinda gorunmesi, urunun o cari/depo/islem icin kesin kabul edilecegi anlamina gelmez.

## Barkod okutma ve urun secimi

- **Okutma** tek barkodu cozumler; **Urun Ara** stok kodu, urun adi veya barkodla aday listeler. Alti haneli stok kodu barkod okuyucuya okutulamazsa arama alanina elle yazilabilir.
- API once Mikro barkod tanimini, bulunamazsa stok kodu veya urunun kuresel numarasini arar. Eslesen urunun ana birimi, aktif/pasif durumu ve depo bilgisi okunur.
- Normal urun barkodunda miktar varsayilan `1` ana birimdir. Koli barkodunda `1 okutma = koli ici miktar` ana birimdir; ekranda ve kayitta `KOLI` diye gosterilen sayi ile stoktaki `ADET` karistirilmamalidir.
- `27` terazi etiketi gomulu miktari normalde **KG** olarak tasir. `29` etiketi **ADET** miktari tasir. `27` etiketi Mikro'da ayni urunun `29` PLU'suyla ve ADET ana birimiyle eslesirse miktar ADET olarak yorumlanir; gercek KG urunleri bu kural degistirmez.
- Barkodun urunu bulmasi tek basina satira ekleme izni vermez. API'nin `isUsableInOperation` karari esas alinir; engelleyici `errors` gosterilir, `warnings` ise tek basina kaydi durdurmaz.
- Pasif urun her islemde engellenir. Sipariste siparise kapalilik; firma mal kabulde mal kabule kapalilik ve DLS kurali; iade/firede cikis blogu dikkate alinir. Depolar arasi sevkte hedef depo/model veya satis blogu bilgi verebilir, ancak tek basina satir eklemeyi engellemez.
- Firma siparisi ve firma mal kabulde secili cariyle urun uyumu kontrol edilir. Firma iadesi kaydinda da secili carinin aktif satin alma sarti veya gercek alis gecmisi dikkate alinir. Depo siparisinde kaynak deponun urun katalogu da kontrol edilir.
- Arama/okutma ekrani erken uyari verir; firma siparisi, firma mal kabul, firma iadesi ve depo siparisi gibi kayitlarda ilgili uyum kurallari API tarafinda Mikro yazimindan once tekrar kontrol edilir.

## Siparis islemleri

### Verilen depo siparisi

- Aynı stok koduna ait alternatif barkodlar aynı ürünü temsil eder. Birim ve koli bilgileri uyumluysa terminal ve web, listedeki pozitif miktara ekleme yapmadan önce kullanıcıya yeni toplamı gösterir. Eski taslaklardaki tekrarlı satırları göndermeden önce kontrol edin.
- Yeni siparişte yalnızca miktarı farklı olan aynı ürün satırlarını API reddeder. Farklı fiyat, açıklama, paket, proje veya sorumluluk merkezi taşıyan satırlar otomatik toplanmaz.

- Giris deposu, kaynak depo ve en az bir urun/miktar gerekir; giris ve kaynak ayni olamaz. Teslim tarihi siparis tarihinden once olamaz.
- Urunun kaynak depodan siparis edilebilirligi kayit oncesi yeniden denetlenir. Depo 50 icin koli/paket miktari kurali ayrica uygulanir.
- Manav kaynagi 56'da aktif `CaseRequestReference` modunda KG urune girilen sayi **kasa talebidir**; Mikro siparisine ayni sayi yazilir. ADET urunde sayi dogrudan adettir.

### Verilen firma siparisi

- Cari, teslim tarihi ve en az bir stok satiri gerekir. Teslim tarihi siparis tarihinden once olamaz; miktar pozitif, fiyat negatif olmayan degerdir.
- Stokun secilen cariye uygunlugu ve siparise kapali olup olmadigi kayit oncesi denetlenir. Siparise kapali olmak mal kabule de kapali olmak anlamina gelmez.
- Onerilen depo/firma siparisini gercek siparise cevirme de ilgili verilen siparis kurallarindan gecer; onerinin gorunmesi otomatik onay degildir.

### Siparis Onay ve Takip (istege bagli)

- Verilen Firma Siparisleri listesindeki `Siparis Onay & Takip` aksiyonundan acilir; ayri rol veya gorev gerekmez.
- Yalniz verilen, normal, iptal edilmemis, acik ve henuz cagrilabilir olmayan siparis satirlari listelenir (`sip_tip=1`, `sip_cins=0`).
- Onay ekranini acmak, bekleyenleri listelemek ve onaylamak icin mevcut siparis `update` yetkisi gerekir. Normal `list` yetkisi onay ekranini acmaz. Onay yalniz `sip_cagrilabilir_fl=1` ve guncelleme tarihini yazar; stok girisi veya mal kabul olusturmaz.
- Satin almacinin kodu once siparis deposundaki `STOK_DEPO_DETAYLARI.sdp_UrunSorumlusuKodu`, bos ise `STOKLAR.sto_urun_sorkod` alanindan; adi `CARI_PERSONEL_TANIMLARI` tablosundan okunur. Personel filtresi evragi secer; evragin diger satirlari ve toplami eksiltilmez.
- **Satin alma onayi su an zorunlu degildir.** Siparissiz firma mal kabul devam eder. Siparis baglansa bile onay durumu kabulun on kosulu degildir; mevcut cari/depo/stok ve iptal/kapanma kontrolleri korunur.
- Akis: siparis olustur -> gerekiyorsa onayla -> urun geldiginde ayri Firma Mal Kabul kaydi olustur.

## Sevk islemleri

### Depolar arasi sevk

- Kaynak, hedef ve transit depolar gecerli olmalidir; kaynak ile hedef ayni olamaz. En az bir pozitif miktarli satir gerekir.
- Siparise bagli satirda siparisin depo, stok, iptal/kapanma durumu ve baglanti bilgisi yeniden kontrol edilir. Sevk gercek cikan miktarla kaydedilir.
- Manav KG icin aktif referans modunda subenin kasa talebi KG siniri degildir: etiketlerden gelen gercek KG sevk edilir ve KG satiri Mikro siparis teslimine baglanmaz. ADET satiri normal siparis baglantisini korur; fazla sevk uyariyla islenebilir.
- Mikro sevki olusmasi, e-irsaliyenin gonderildigi anlamina gelmez; e-belge ayri adimdir.

### Firma sevki

- Cari, depo ve pozitif miktarli urun satiri gerekir. Firma hareketinde ana birim kullanilir; koli katsayisi birim kodu olarak gonderilmez.
- Bu ekran toptan firma sevki icindir; kasa kaynakli perakende `PS` satisi bu akisin e-irsaliye adayi degildir.
- Sevk kaydi ile e-irsaliye gonderimi farkli islemlerdir.

## Mal kabul islemleri

### Firma mal kabul

- Cari, belge seri/sirasi ve en az bir urun gerekir. Ayni seri/sira veya ayni resmi belge tekrar kabul edilmez. Stok-cari uyumu ve mal kabule kapalilik kayittan once kontrol edilir.
- Her satirda `irsaliye miktari > 0`, `0 <= fiili kabul <= irsaliye miktari` olmalidir. Fark, otomatik firma iadesine doner; ornek: irsaliye 10, fiili 8 -> giris 10, iade 2, net stok 8.
- Subede normal dogrudan firma kabul kuralinin varsayilani **model 99**'dur. Baska model urun belgeyi eslestirmek icin irsaliye miktariyla, **fiili kabul 0** ve otomatik tam iade ile kaydedilebilir; sube net stogu 0 kalir. Fiili kabul pozitifse kayit reddedilir. Kaynak depoda model-depo eslesmesi gecerlidir.
- Siparise bagli kabulde siparisin cari, depo, stok ve acik satir durumu dogrulanir. Iade evragi olusmasi e-irsaliyenin gonderildigi anlamina gelmez.
- Model kuralinin `Enforce / Warn / Disabled` davranisi API Ayarlari'ndan degisebilir; bu maddeler varsayilan `Enforce` icindir.

### Depo mal kabul

- Yeni stok girisi yazmak yerine mevcut gelen depo sevki satirlari kabul edilir. Evrak ve her hareket satiri eslestirilmeli; baska evraga ait veya tekrar eden satir kabul edilmez.
- Kabul miktari negatif olamaz. Angular mevcut manuel miktar girisini korur; barkodlu satir kontrolu terminale ozeldir. Tam sevk girer, eksik fark kadar depo iadesi olusur; 50'ye donuste mevcut otomatik siparis de olusur. `0` kabul tam fark iadesidir; terminalde bos satir otomatik sifir sayilmaz. Fazla miktar bu modda kabul edilmez. Eski istemciler ve gelen depo iadelerinde mevcut fark kaydi davranisi korunur. [Ayrintilar](DEPO_MAL_KABUL_BARKOD_VE_FARK_IADESI.md).

## Iade islemleri

### Depo iadesi

- Kaynak, hedef ve transit depolar gerekir; kaynak ile hedef farkli olmalidir. Pozitif miktarli en az bir satir gerekir.
- Giden iade kaynak stokundan cikar; hedefteki kabul ayri depo mal kabul akisidir. E-irsaliye gonderimi de ayri adimdir.

### Firma iadesi

- Cari, depo ve pozitif miktarli satir gerekir; firma hareketlerinde ana birim kullanilir.
- Stok-cari uyumu, aktif satin alma sartina **veya** dogrulanmis alis gecmisine gore kayittan once kontrol edilir. Kilitli/kapali cariyle kayit yapilmaz.
- Iade kaydi e-irsaliyenin kendiliginden gonderildigi anlamina gelmez.

## Stok islemleri

### Sayim sonucu

- En az bir stok satiri gerekir. Sayilan miktar `0` olabilir (rafta yok), negatif olamaz. Kayit Mikro sayim sonucudur; otomatik satis veya SKT takibi degildir.
- Koli barkodu okutulursa koli ici miktar ana birime cevrilir; kaydedilen/gosterilen sayim miktari ana birimdedir (ornegin 1 koli x 10 = 10 ADET).

### Zayiat fisi ve masraf fisi

- Olusturan, onaylayan ve en az bir stok satiri gerekir. Miktar pozitif, stok kodu dolu olmalidir; belge tarihi hareket tarihinden once olamaz.
- Zayiat veya masraf kaydi stok fisidir; SKT raf kontrolundeki `zayiat yapildi` notu tek basina bu fisi olusturmaz.

### Virman

- En az bir stok satiri, pozitif miktar ve gecerli hareket tipi gerekir. Tarih sirasi ve birim kontrol edilir.
- Kayit secilen virman hareketlerini Mikro'ya yazar; stok sayimi veya firma sevki yerine gecmez.

### SKT raf kontrolu

- Barkod/stok, SKT ve rafta gorulen miktar kaydedilir. ADET urunde miktar tam sayi olmalidir.
- Ayni urunun **farkli SKT tarihleri ayri** takip edilir. Ayni tarih yeniden kontrol edilirse son miktar oncekinin yerine gecer, uzerine eklenmez.
- Bu kayit yalniz raf gozlemidir; Mikro stok hareketi, satis dusumu veya otomatik zayiat olusturmaz.

## Kasa ve manav islemleri

### Kasa sayimi / icmal

- Gecerli sube, kasa, tarih, kasiyer, yonetici ve en az bir detay gerekir. Z raporu/kasa eslesmesi ve mevcut icmal cakismalari kontrol edilir.
- Eski kasada sayisal Z No ve otomatik Z tutari okuma korunur. Yeni PAV kasada Z / Rapor No harf-rakam kabul eder; tutar elle girilir. Tam referans `Summaries.ReportNo`, eski sayisal deger `ZReportNo` alaninda tutulur; ayni sube/kasa/gun/rapor tekrar kaydedilemez.
- Icmal ile kasa hareket aktarimi ayri islemlerdir; icmal kaydi her satisin otomatik Mikro'ya aktarildigi anlamina gelmez.

### Banknot takibi ve etiket belgesi

- Banknot takibinde tarih ve negatif olmayan tutarlar gerekir. Etiket belgesinde en az bir urun satiri ve urun kodu gerekir.
- Bu kayitlar firma mal kabul veya stok sayim evragi olusturmaz.

### Manav mal kabul ve etiket

- Tedarikci/stok ve fiziksel agirlik-etiket bilgileri kontrol edilir. Etiket onizlemesi, mal kabul kaydi ve Mikro'ya aktarim farkli adimlardir.
- Mikro'ya aktarilmis kabul kaydi tekrar duzenlenemez veya silinemez. Aktarimdan once kayit ve fatura/etiket karsilastirmasi kontrol edilmelidir.

## Kapsam disi ve ayrintili rehberler

- `Alinan Firma Siparisleri` ve `Alinan Depo Siparisleri` icindeki genel `POST /` create rotalari su an `501 Not Implemented` doner; bunlar calisan yeni kayit ekranlari degildir.
- Manav modlari ve miktar baglantisi: [MANAV_KASA_SIPARIS_SEVK_AKISI.md](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/MANAV_KASA_SIPARIS_SEVK_AKISI.md)
- Firma kabul istisnalari: [FIRMA_MAL_KABUL_SENARYO.md](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/FIRMA_MAL_KABUL_SENARYO.md)
- Depo kabul farklari: [DEPO_MAL_KABUL_ISLEYIS.md](DEPO_MAL_KABUL_ISLEYIS.md)
- Guvenli tekrar ve belirsiz sonuc: [TERMINAL_GUVENLI_CREATE_AKISI.md](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/TERMINAL_GUVENLI_CREATE_AKISI.md)
- SKT gozlem kurallari: [SKT_RAF_KONTROLU.md](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/SKT_RAF_KONTROLU.md)
- Barkod, terazi ve urun arama ayrintilari: [BARKOD_COZUMLEME_VE_ARAMA_REHBERI.md](https://github.com/srdlzsy/MerkezAp-/blob/main/docs/BARKOD_COZUMLEME_VE_ARAMA_REHBERI.md)
