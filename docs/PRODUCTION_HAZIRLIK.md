# Production ve geliştirme ayarları

## Hangi değer geçerli?

[Program.cs](../src/FurpaMerkezApi.WebApi/Program.cs) temel dosyayı ve ortam dosyasını ASP.NET Core yapılandırmasıyla okur. Ortam değişkenleri ve çalıştırma parametreleri değerleri değiştirebilir. Yalnız Development ortamında ayrıca `appsettings.Local.json` eklenir. Sonrasında katalogda desteklenen alanlar için [API Ayarları](API_RUNTIME_AYAR_YONETIMI.md) kaynağı devreye girebilir. Bir dosyanın içeriği çalışan sunucunun etkin ayarlarının tamamını kanıtlamaz.

| Ayar | Development dosyası | Production dosyası |
|---|---|---|
| `Hosting:EnableSwagger` | Açık | Açık |
| `Hosting:ExposeDiagnosticsOnRoot` | Açık | Kapalı |
| `Hosting:EnforceHttps` | Kapalı | Kapalı |
| `Hosting:UseHsts` | Kapalı | Kapalı |
| `StartupTasks:ApplyAuthMigrations` | Açık | Kapalı |
| `StartupTasks:SynchronizePermissionCatalog` | Açık | Kapalı |
| `StartupTasks:SynchronizeWarehouseUsers` | Açık | Kapalı |

[Başlangıç görevleri](../src/FurpaMerkezApi.WebApi/Configuration/WebApplicationExtensions.cs) etkinse uygulama açılırken veritabanına yazabilir. Bir geliştirme ortamını hazırlarken önce tüm bağlantıları ve otomatik işleri izole edin. `appsettings.Local.json` dosyasını yayın paketine veya Git'e eklemeyin.

## Bağlantılar

Production doğrulaması `ConnectionStrings:AuthConnection`, `ConnectionStrings:FurpaConnection`, seçilen Mikro bağlantıları ve `Jwt:SecretKey` değerlerini kontrol eder. `AxataSynchronization:Enabled` açıksa `ConnectionStrings:AxataConnection` gerekir. Shopigo, e-belge, HKS ve Trendyol gibi modüllerin kendi bağımlılıklarını ayrıca kontrol edin. Ortam değişkeninde anahtar ayıracı çift alt çizgidir, örneğin `ConnectionStrings__AuthConnection`.

| `MikroDatabase:Profile` | Okuma | Yazma |
|---|---|---|
| `Test` | `testMikroConnection` | `testMikroConnection` |
| `Live` | `MikroConnection` | `MikroConnection` |
| `Split` veya boş | `MikroConnection` | `MikroWriteConnection`, boşsa `testMikroConnection` |

Production ortamında `MikroDatabase:ExpectedDatabase` doluysa seçilen bağlantıların veritabanı adları bu değerle karşılaştırılır. Mikro profilinin seçimi Auth, Furpa, AXATA, Shopigo ve dış servisleri değiştirmez. [Veri akışı](PROJE_GENEL_ISLEYISI.md) · [Yayın sırası](CANLIYA_GECIS_KONTROL_LISTESI.md).

## Mikro API yazma audit

- Mikro API yazma kayitlari varsayilan olarak aciktir: `MikroApiWriteAudit__Enabled=true`
- Kapatmak icin: `MikroApiWriteAudit__Enabled=false`
- Saklanan response uzunlugu en fazla 8000 karakterdir: `MikroApiWriteAudit__MaxResponseLength=8000`
- Payload'in kendisi saklanmaz; SHA-256 hash'i kaydedilir
- Evrak seri/sira, depo, satir sayisi ve sonuc kaynagi ayri kolonlara yazilir
- Normal DB readback basarisi `Verified`, belirsiz sonuc sonrasi recovery `RecoveredAfterUnknown` olarak ayrilir
- Audit kaydi basarisiz olursa asil Mikro yazma islemi durdurulmaz, warning log uretilir
- Ozelligin acilmasindan once audit migration'lari Auth veritabanina uygulanmalidir

## Acilista acmak istersen

- Auth migration icin: `StartupTasks__ApplyAuthMigrations=true`
- Yetki katalok senkronu icin: `StartupTasks__SynchronizePermissionCatalog=true`
- Depo kullanici otomatik olusturma icin: `StartupTasks__SynchronizeWarehouseUsers=true`

## CORS

- UI domainlerini `Cors__AllowedOrigins__0`, `Cors__AllowedOrigins__1` ... ile ver
- Ornek:
- `Cors__AllowedOrigins__0=https://panel.firma.com`
- `Cors__AllowedOrigins__1=https://mobile.firma.com`

## Data protection

- Kalici key klasoru tanimla:
- `DataProtection__KeysPath=D:\\Furpa\\DataProtectionKeys`
- Birden fazla instance varsa ortak ve kalici klasor kullan

## Operasyon export klasoru

- Terazi/urun/kasiyer dosyalari icin yazilabilir bir klasor tanimla:
- `OperationsExport__BasePath=D:\\Furpa\\OperationsExports`
- Klasoru olusturup IIS AppPool kimligine Modify izni ver:
- `New-Item -ItemType Directory -Path "D:\\Furpa\\OperationsExports" -Force`
- `icacls "D:\\Furpa\\OperationsExports" /grant "IIS AppPool\\FurpaMerkezApi(Serdal):(OI)(CI)M"`
- AppPool adi farkliysa komuttaki `FurpaMerkezApi(Serdal)` kismini IIS'teki gercek Application Pool adiyla degistir.
- `OperationsExport__BasePath` bos birakilirsa varsayilan yol publish klasoru altindaki `App_Data\\OperationsExports` olur; bu klasor de ayni sekilde yazma izni ister.

## Ağ ve sağlık kontrolü

Production dosyasında `ReverseProxy:Enabled` ve `ReverseProxy:TrustAllNetworks` kapalıdır. Önünde proxy varsa gerçek ağ yolunu doğrulayın ve yalnız güvenilen proxy adreslerini tanımlayın. HTTPS yönlendirmesi ve HSTS için IIS, proxy ve uygulama katmanlarını birlikte kontrol edin. Swagger erişimini hedef ağ ve erişim politikasına göre sınırlandırın.

- `GET /health/live` uygulamanın yanıt verebildiğini gösterir.
- `GET /health/ready` Auth, Furpa, Mikro okuma ve yazma, kayıtlıysa AXATA ve Shopigo bağlantıları, operasyon dışa aktarma klasörü ve arka plan işleri hakkında sonuç verir. Bir işin bekleyen satırlarını ayrıca [worker ekranından](WORKER_YONETIM_VE_MUDAHALE_REHBERI.md) inceleyin.

## Loglama

- Varsayılan dosyalar `logs\YYYY-MM\` içinde `information-YYYY-MM-DD.log`, `warnings-YYYY-MM-DD.log` ve `errors-YYYY-MM-DD.log` adlarıyla oluşur.
- Büyük dosyalar `.001.log` gibi numaralı parçalara ayrılır. Önceki günlerin arşivleri `.log.gz` uzantısı taşır.
- [Log bakımı, saklama süreleri ve yayın kontrolü](LOG_VE_PERFORMANS_IYILESTIRMELERI.md)
- Her response icinde `X-Correlation-Id` header'i doner
- ProblemDetails cevaplarinda `correlationId` alani da olur

## Log ayarlari

- `Logging__File__Enabled=true`
- `Logging__File__BasePath=D:\\Furpa\\Logs`
- `Logging__File__MinimumLevel=Information`
- `Logging__File__FastReadThresholdMs=1000`
- `Logging__File__UseBackgroundWriter=true`
- `Logging__File__MaintenanceEnabled=true` yalnız API log klasörü doğrulandıktan sonra etkinleştirilir.
