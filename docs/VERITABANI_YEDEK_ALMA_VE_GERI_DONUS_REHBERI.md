# Veritabani Yedek Alma ve Geri Donus

Bu rehber, SQL Server veritabanlari icin SQL Server Management Studio
(SSMS) uzerinden temel yedek alma ve geri yukleme adimlarini anlatir.
Ornek veritabani adi: `VERITABANI_ADI`.

## 1. Yedek Alma

1. SSMS'i ac ve veritabaninin bulundugu SQL Server'a baglan.
2. **Databases** altinda ilgili veritabanina sag tikla.
3. **Tasks > Back Up...** sec.
4. **Backup type** alanini **Full** yap.
5. Tek seferlik manuel yedek icin **Copy-only backup** secenegini isaretle.
6. **Destination** bolumunde bu isleme ait tek hedef kalacak sekilde listeyi
   duzenle ve **Add** ile dosya yolunu belirt. Ornek:
   `D:\SQL_Yedek\VERITABANI_ADI_20261224_1111.bak`.
7. **Media Options** bolumunde **Verify backup when finished** ve
   **Perform checksum before writing to media** seceneklerini isaretle.
8. **OK** ile baslat. Basarili tamamlandi mesajini bekle.

Dosya yolundaki klasor SQL Server'in calistigi sunucuda bulunmali veya
sunucunun erisebildigi bir ag paylasimi olmali. SQL Server servis hesabinin
bu klasore yazma izni bulunmali. Her yedek icin farkli dosya adi kullan.

**Sonuc:** Veritabaninin yedegi bir `.bak` dosyasina alinir. Veritabani
calismaya devam eder; buyuk yedekleri sakin saatlerde almak uygundur.

## 2. Yedegi Kontrol Etme

- Yedek dosyasinin olustugunu, tarihini ve boyutunu kontrol et.
- Dosyanin varligi tek basina yeterli degildir; dogrulamanin da basarili
  tamamlandigini kontrol et.
- En kapsamli kontrol, yedegi farkli bir veritabani adiyla geri yukleyip
  tablolarin ve kayitlarin acildigini gormektir.

`.bak` dosyasi normal bir belge gibi acilmaz; SQL Server'a geri yuklenir.

## 3. Ayri Bir Veritabani Olarak Geri Yukleme

Deneme veya eski kayitlara bakmak icin mevcut veritabanina dokunmadan acilir.

1. SSMS'te **Databases** uzerine sag tikla ve **Restore Database...** sec.
2. **Source > Device > ... > Add** ile `.bak` dosyasini sec.
3. **Destination > Database** alanina yeni bir ad yaz:
   `VERITABANI_ADI_TEST`.
4. **Files** bolumunde veri ve log dosyalarinin **Restore As** yollarini
   kontrol et. Mevcut dosyalarla ayni olmayan, kullanilmayan dosya adlari sec.
5. **Overwrite the existing database (WITH REPLACE)** secenegini isaretleme.
6. **OK** ile geri yukle. Ardindan **Databases > Refresh** yap.
7. Yeni veritabaninin tablolarini ve ornek kayitlarini kontrol et.

**Sonuc:** Eski veritabani yerinde kalir; yedek ayri bir kopya olarak acilir.

## 4. Mevcut Veritabanini Yedege Dondurme

Bu islem, mevcut veritabanini secilen yedegin durumuna getirir.

1. Mevcut durumun da yeni bir yedegini al.
2. Veritabanini kullanan uygulamalari ve ilgili arka plan islemlerini durdur.
3. **Databases > Restore Database...** ekranindan yedek dosyasini sec.
4. **Destination > Database** alaninda geri donulecek mevcut veritabanini sec.
5. **Files** bolumunde hedef veri ve log dosyalarini kontrol et.
6. Tamamen yedekteki duruma donulecekse **Options** bolumunde
   **Overwrite the existing database (WITH REPLACE)** ve
   **Close existing connections to destination database** seceneklerini sec.
   **Recovery state**, **RESTORE WITH RECOVERY** olmali.
7. **OK** ile geri yukle. Veritabaninin **Online** oldugunu ve kayitlari kontrol et.
8. Uygulamalari tekrar baslat ve ornek bir ekran/sorguyla kontrol et.

**Not:** Hedef veritabani ve dosya yollarini onaylamadan isleme baslama.

## Kisa Ozet

| Islem | Ne yapar? |
|---|---|
| Back Up | Veritabanindan `.bak` yedek dosyasi olusturur. |
| Verify | Yedek dosyasinin okunabilirligini ve yedek butunlugunu kontrol eder; gercek geri yukleme testi degildir. |
| Restore - yeni ad | Yedegi mevcut veritabanina dokunmadan ayri bir kopya olarak acar. |
| Restore - mevcut ad | Mevcut veritabanini secilen yedegin durumuna getirir. |

Resmi referans: [Microsoft SQL Server SSMS yedekten geri yukleme rehberi](https://learn.microsoft.com/en-us/sql/relational-databases/backup-restore/restore-a-database-backup-using-ssms).
