# Furpa Merkez API

Şubeler, merkez ve depolar aynı API üzerinden sipariş, sevk, mal kabul, stok, kasa, muhasebe ve e-belge işlemlerini yürütür. İstemciler Angular ve el terminalidir.

**İlk gün** → [Doküman haritası](docs/README.md) · [Ekrandan koda modül rehberi](docs/MODUL_REHBERI.md) · [Veri kaynakları](docs/PROJE_GENEL_ISLEYISI.md)

**Canlıda sorun** → [İlk müdahale](docs/OPERASYON_HIZLI_MUDAHALE.md) · [Arka plan işleri](docs/WORKER_YONETIM_VE_MUDAHALE_REHBERI.md) · [İndeksler](docs/MIKRO_SORGU_VE_INDEX_ENVANTERI.md)

## İlk doğrulama

[global.json](global.json) SDK sürümünü ve geçiş politikasını belirler. Web API ve testlerin hedefi `net9.0`. Depo kökünde PowerShell kullanın.

```powershell
dotnet --version
dotnet --list-runtimes
dotnet restore FurpaMerkezApi.sln
dotnet build FurpaMerkezApi.sln --no-restore
dotnet test tests/FurpaMerkezApi.WebApi.Tests --no-build --filter "FullyQualifiedName~ApiDocumentationContractTests"
```

Sözleşme testi uygulamanın test sunucusunu kullanır. Rota, yanıt şeması, modül dizini ve indeks envanterinin kaynaklarla uyumunu denetler. API'yi gerçek bağlantılarla başlatmanız gerekmez.

## Yerel API'yi çalıştırmadan önce

**Development ayarlarında migration, yetki kataloğu ve depo kullanıcısı senkronizasyonu açıktır.** Yanlış hedefe bağlanmak uygulama açılırken veri yazabilir.

1. [Ayarların nasıl yüklendiğini](docs/PRODUCTION_HAZIRLIK.md) okuyun. `src/FurpaMerkezApi.WebApi/appsettings.Local.json` yalnız Development ortamında yüklenir. Parola, anahtar, gerçek bağlantı dizesi ve erişim token'ı commit etmeyin.
2. Auth, Furpa ve Mikro bağlantılarını izole test hedeflerine yönlendirin. `MikroDatabase:Profile=Test` yalnız Mikro bağlantılarını değiştirir. Diğer bağlantıları, etkin worker'ları ve dış servislere yazma ayarlarını ayrıca kontrol edin.
3. İlk incelemede açılışta veri değişmesini istemiyorsanız üç `StartupTasks` değerini kapalı tutun. Bu durumda test veritabanının şema ve yetki hazırlığını önceden tamamlayın.

```powershell
dotnet run --project src/FurpaMerkezApi.WebApi --launch-profile http
```

İkinci PowerShell penceresinden kontrol edin.

```powershell
Invoke-RestMethod http://localhost:5228/health/live
Invoke-RestMethod http://localhost:5228/health/ready
```

İlk çağrı süreç yanıtını, ikinci çağrı bağımlılıkların hazır olmasını sınar. Development profilinde [Swagger](http://localhost:5228/swagger) kullanılabilir.

## İlk değişiklik

[Controller](src/FurpaMerkezApi.WebApi/Controllers) → [istek ve yanıt](src/FurpaMerkezApi.Application/Modules) → [iş kuralı ve sorgu](src/FurpaMerkezApi.Infrastructure/Modules) → [test](tests). Kalıcı varlıklar [Domain](src/FurpaMerkezApi.Domain) katmanındadır. Yeni bir sayfa için eylem yetkisiyle depo kapsamını birlikte doğrulayın.

- [Geliştirici rehberi](docs/GELISTIRICI_DEVAM_REHBERI.md) geliştirme, sözleşme üretimi ve test komutlarını açıklar.
- [tools/verify.ps1](tools/verify.ps1) restore, Release derlemesi, test ve geçişli bağımlılık taramasını çalıştırır. SQL Server testleri ayrıca yapılandırılır. Sadece geçici veritabanı oluşturup silebilen test ortamını kullanın.
- [Yayın kontrol listesi](docs/CANLIYA_GECIS_KONTROL_LISTESI.md) sürüm, migration, doğrulama ve geri dönüş adımlarını içerir.
