using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed class ShopigoLabelPromotionLookupTests
{
    [Fact]
    public async Task CanceledLookup_DoesNotReturnAnEmptySuccessfulResult()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var lookup = new ShopigoLabelPromotionLookup(new ConfigurationBuilder().Build(), cache,
            NullLogger<ShopigoLabelPromotionLookup>.Instance);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            lookup.GetActiveProductCodesAsync(129, cancellation.Token));
    }
}
