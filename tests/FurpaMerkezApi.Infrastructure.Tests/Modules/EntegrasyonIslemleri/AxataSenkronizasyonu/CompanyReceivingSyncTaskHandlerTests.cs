using System.Text.Json;
using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Application.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;
using FurpaMerkezApi.Infrastructure.Modules.SiparisIslemleri.Common;
using FurpaMerkezApi.Infrastructure.Persistence;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.AxataSenkronizasyonu;

public sealed class CompanyReceivingSyncTaskHandlerTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Live_SerieslessOrderIsDeferredWithoutDispatchOrSentFlag(string? serie)
    {
        await using var mikro = CreateMikroContext();
        await using var auth = CreateAuthContext();
        var order = CreateOrder(serie, 974);
        mikro.SIPARISLERs.Add(order);
        await mikro.SaveChangesAsync();
        var clock = new MutableClock();
        var handler = CreateHandler(mikro, auth, clock);
        var context = CreateContext(AxataSynchronizationJobExecutionMode.Live);

        var first = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(0, first.AffectedRecordCount);
        Assert.Contains("Veri bekleyen=1", first.Message);
        var state = await auth.AxataSynchronizationDocumentStates.SingleAsync();
        Assert.Equal($"{serie}.974".Trim(), state.DocumentKey);
        Assert.Contains("evrak serisi bos", state.LastError);
        Assert.Contains("Depo=50, Cari=32012754, Sira=974", state.LastError);
        Assert.Equal(1, state.FailureCount);
        Assert.Equal(clock.UtcNow.AddMinutes(15), state.NextAttemptAtUtc);
        Assert.Equal(string.Empty, order.sip_special1);
        Assert.Equal(serie, order.sip_evrakno_seri);

        var second = await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.Contains("Veri bekleyen=0, ertelenen=1", second.Message);
        Assert.Equal(1, state.FailureCount);

        clock.UtcNow = clock.UtcNow.AddMinutes(16);
        await handler.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(2, state.FailureCount);
        Assert.Equal(clock.UtcNow.AddHours(1), state.NextAttemptAtUtc);
        Assert.Equal(1, await mikro.SIPARISLERs.CountAsync());
    }

    [Fact]
    public async Task Preview_SerieslessOrderShowsWarningAndOtherOrderStillHasDetails()
    {
        await using var mikro = CreateMikroContext();
        await using var auth = CreateAuthContext();
        mikro.SIPARISLERs.AddRange(CreateOrder(string.Empty, 974), CreateOrder("F50", 975));
        await mikro.SaveChangesAsync();
        var handler = CreateHandler(mikro, auth, new MutableClock());

        var preview = await handler.PreviewAsync(
            CreateContext(AxataSynchronizationJobExecutionMode.DryRun), 10, CancellationToken.None);

        Assert.Equal(2, preview.TotalRecordCount);
        Assert.Equal(2, preview.ReturnedRecordCount);
        var invalid = Assert.Single(preview.Items, item => item.Key == ".974");
        Assert.Contains("evrak serisi bos", invalid.Summary);
        using var payload = JsonDocument.Parse(invalid.PayloadJson);
        Assert.False(payload.RootElement.GetProperty("canDispatch").GetBoolean());
        var valid = Assert.Single(preview.Items, item => item.Key == "F50.975");
        using var validPayload = JsonDocument.Parse(valid.PayloadJson);
        Assert.Equal(975, validPayload.RootElement.GetProperty("header").GetProperty("DocumentOrderNo").GetInt32());
        Assert.Empty(await auth.AxataSynchronizationDocumentStates.ToArrayAsync());
    }

    [Fact]
    public async Task DryRun_SerieslessOrderDoesNotBlockValidOrderOrWriteRetryState()
    {
        await using var mikro = CreateMikroContext();
        await using var auth = CreateAuthContext();
        mikro.SIPARISLERs.AddRange(CreateOrder(string.Empty, 974), CreateOrder("F50", 975));
        await mikro.SaveChangesAsync();
        var handler = CreateHandler(mikro, auth, new MutableClock());

        var result = await handler.ExecuteAsync(
            CreateContext(AxataSynchronizationJobExecutionMode.DryRun), CancellationToken.None);

        Assert.Equal(1, result.AffectedRecordCount);
        Assert.Contains("Veri bekleyen=1", result.Message);
        Assert.Empty(await auth.AxataSynchronizationDocumentStates.ToArrayAsync());
        Assert.All(await mikro.SIPARISLERs.ToArrayAsync(), order => Assert.Equal(string.Empty, order.sip_special1));
    }

    private static CompanyReceivingSyncTaskHandler CreateHandler(
        MikroDbContext mikro, AuthDbContext auth, IClock clock)
    {
        var options = new StaticOptionsMonitor(new AxataSynchronizationOptions());
        var stateService = new AxataSynchronizationDocumentStateService(
            auth, clock, options, NullLogger<AxataSynchronizationDocumentStateService>.Instance);

        // Unused transports deliberately fail if an invalid document reaches dispatch.
        return new CompanyReceivingSyncTaskHandler(
            new CompanyOrderListQueryExecutor(mikro), new CompanyOrderDetailQueryExecutor(mikro),
            options, null!, null!, null!, null!, stateService,
            NullLogger<CompanyReceivingSyncTaskHandler>.Instance);
    }

    private static AxataSynchronizationTaskExecutionContext CreateContext(AxataSynchronizationJobExecutionMode mode) =>
        new(Guid.NewGuid(), AxataSynchronizationCatalog.GetRequired("company-receiving-sync"),
            mode, 50, Guid.NewGuid(), DateTime.UtcNow);

    private static SIPARISLER CreateOrder(string? serie, int orderNo) => new()
    {
        sip_Guid = Guid.NewGuid(),
        sip_create_date = DateTime.Today,
        sip_tarih = DateTime.Today,
        sip_tip = 1,
        sip_cins = 0,
        sip_evrakno_seri = serie,
        sip_evrakno_sira = orderNo,
        sip_satirno = 0,
        sip_musteri_kod = "32012754",
        sip_stok_kod = "000219",
        sip_miktar = 3,
        sip_teslim_miktar = 0,
        sip_depono = 50,
        sip_special1 = string.Empty
    };

    private static MikroDbContext CreateMikroContext() => new(
        new DbContextOptionsBuilder<MikroDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static AuthDbContext CreateAuthContext() => new(
        new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed class MutableClock : IClock
    {
        public DateTime UtcNow { get; set; } = DateTime.UtcNow;
    }

    private sealed class StaticOptionsMonitor(AxataSynchronizationOptions value) : IOptionsMonitor<AxataSynchronizationOptions>
    {
        public AxataSynchronizationOptions CurrentValue => value;
        public AxataSynchronizationOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<AxataSynchronizationOptions, string?> listener) => null;
    }
}
