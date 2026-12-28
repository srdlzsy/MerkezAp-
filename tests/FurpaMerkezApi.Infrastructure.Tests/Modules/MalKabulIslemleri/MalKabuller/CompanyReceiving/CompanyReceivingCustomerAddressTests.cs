using FurpaMerkezApi.Infrastructure.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro;
using FurpaMerkezApi.Infrastructure.Persistence.Mikro.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.MalKabulIslemleri.MalKabuller.CompanyReceiving;

public sealed class CompanyReceivingCustomerAddressTests
{
    [Theory]
    [InlineData(3, 7, 3)]
    [InlineData(null, 7, 7)]
    [InlineData(null, null, 1)]
    [InlineData(0, 7, 1)]
    [InlineData(null, -1, 1)]
    public async Task AddressLookup_PreservesShippingPriorityAndFallback(int? shipping, int? invoice, int expected)
    {
        await using var db = CreateContext();
        db.CARI_HESAPLARs.Add(new CARI_HESAPLAR
        {
            cari_Guid = Guid.NewGuid(),
            cari_kod = "C1",
            cari_sevk_adres_no = shipping,
            cari_fatura_adres_no = invoice
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var address = await CreateCompanyReceivingUseCase.GetCustomerAddressNoAsync(db, "C1", CancellationToken.None);

        Assert.Equal(expected, address);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task AddressLookup_RejectsMissingCustomer()
    {
        await using var db = CreateContext();
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            CreateCompanyReceivingUseCase.GetCustomerAddressNoAsync(db, "missing", CancellationToken.None));
    }

    private static MikroWriteDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<MikroWriteDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
