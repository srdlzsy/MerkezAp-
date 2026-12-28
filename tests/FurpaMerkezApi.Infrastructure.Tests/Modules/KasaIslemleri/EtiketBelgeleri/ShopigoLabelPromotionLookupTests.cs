using FurpaMerkezApi.Infrastructure.Modules.KasaIslemleri.EtiketBelgeleri;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.KasaIslemleri.EtiketBelgeleri;

public sealed class ShopigoLabelPromotionLookupTests
{
    [Fact]
    public async Task ParallelReadsShareOnlyTheSameBranchAndWaiterCanCancel()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var lookup = new ShopigoLabelPromotionLookup(new ConfigurationBuilder().Build(), cache,
            NullLogger<ShopigoLabelPromotionLookup>.Instance);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async Task<IReadOnlyCollection<ShopigoLabelPromotionLookup.PromotionCandidate>> Read(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            await release.Task.WaitAsync(token);
            return [];
        }

        var first = lookup.GetOrLoadAsync(101, Read, default);
        var same = lookup.GetOrLoadAsync(101, Read, default);
        var second = lookup.GetOrLoadAsync(102, Read, default);
        using var cts = new CancellationTokenSource();
        var waiter = lookup.GetOrLoadAsync(101, Read, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        release.SetResult();
        await Task.WhenAll(first, same, second);
        await lookup.GetOrLoadAsync(101, Read, default);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CanceledLeaderDoesNotCancelOtherCallers()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var lookup = new ShopigoLabelPromotionLookup(new ConfigurationBuilder().Build(), cache,
            NullLogger<ShopigoLabelPromotionLookup>.Instance);
        using var owner = new CancellationTokenSource();
        var first = lookup.GetOrLoadAsync(101, async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return [];
        }, owner.Token);
        var retry = lookup.GetOrLoadAsync(101, _ => Task.FromResult<
            IReadOnlyCollection<ShopigoLabelPromotionLookup.PromotionCandidate>>([]), default);
        owner.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.Empty(await retry.WaitAsync(TimeSpan.FromSeconds(5)));
    }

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
