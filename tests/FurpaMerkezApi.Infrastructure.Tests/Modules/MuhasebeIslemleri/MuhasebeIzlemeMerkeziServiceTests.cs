using FurpaMerkezApi.Application.Modules.KasaIslemleri.KasaHareketAktarimi;
using FurpaMerkezApi.Application.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using FurpaMerkezApi.Infrastructure.Modules.MuhasebeIslemleri.MuhasebeIzlemeMerkezi;
using FurpaMerkezApi.Infrastructure.Persistence.Shopigo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.MuhasebeIslemleri;

public sealed class MuhasebeIzlemeMerkeziServiceTests
{
    private static MuhasebeIzlemeMerkeziService CreateService()
    {
        var shopigoOptions = new DbContextOptionsBuilder<ShopigoCiroDbContext>()
            .UseInMemoryDatabase($"shopigo-test-{Guid.NewGuid():N}")
            .Options;
        var shopigo = new ShopigoCiroDbContext(shopigoOptions);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:MikroConnection"] = "Server=localhost;Database=MikroTest;",
                ["ConnectionStrings:FurpaConnection"] = "Server=localhost;Database=FurpaTest;",
                ["ConnectionStrings:AuthConnection"] = "Server=localhost;Database=AuthTest;"
            })
            .Build();

        return new MuhasebeIzlemeMerkeziService(
            shopigo,
            null!,
            config,
            NullLogger<MuhasebeIzlemeMerkeziService>.Instance);
    }

    [Fact]
    public async Task GetDonemAnaliziAsync_RejectsRangesWithMoreThan31CalendarDays()
    {
        var service = CreateService();
        var end = DateTime.Today.AddDays(-1);
        var start = end.AddDays(-31);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetDonemAnaliziAsync(new MuhasebeIzlemeAralikRequest(start, end, null), CancellationToken.None));

        Assert.Contains("31", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetKdvMatrahMutabakatAsync_RejectsEndDateBeforeStartDate()
    {
        var service = CreateService();
        var start = DateTime.Today.AddDays(-2);
        var end = DateTime.Today.AddDays(-5);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetKdvMatrahMutabakatAsync(new MuhasebeIzlemeAralikRequest(start, end, null), CancellationToken.None));
    }

    [Fact]
    public async Task GetYevmiyeSaglikAsync_RejectsFutureDate()
    {
        var service = CreateService();
        var today = DateTime.Today;
        var tomorrow = today.AddDays(1);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetYevmiyeSaglikAsync(new MuhasebeIzlemeAralikRequest(today, tomorrow, null), CancellationToken.None));
    }

    [Fact]
    public async Task GetYevmiyeDetayAsync_RequiresSlipNoOrWarehouseAndZNo()
    {
        var service = CreateService();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GetYevmiyeDetayAsync(new YevmiyeDetayRequest(DateTime.Today.AddDays(-1), null, 110, null), CancellationToken.None));
    }
}
