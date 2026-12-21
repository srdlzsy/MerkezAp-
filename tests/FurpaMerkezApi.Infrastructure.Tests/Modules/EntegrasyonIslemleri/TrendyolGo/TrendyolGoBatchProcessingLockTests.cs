using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.EntegrasyonIslemleri.TrendyolGo;

public sealed class TrendyolGoBatchProcessingLockTests
{
    [Fact]
    public async Task SameBatch_CannotBeProcessedTwice_UntilOwnerReleasesLock()
    {
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var taskId = Guid.NewGuid();
        var owner = await TrendyolGoBatchProcessingLock.TryAcquireAsync(db, taskId, CancellationToken.None);
        Assert.NotNull(owner);
        Assert.Null(await TrendyolGoBatchProcessingLock.TryAcquireAsync(db, taskId, CancellationToken.None));
        await owner.DisposeAsync();
        await using var nextOwner = await TrendyolGoBatchProcessingLock.TryAcquireAsync(db, taskId, CancellationToken.None);
        Assert.NotNull(nextOwner);
    }

    [Fact]
    public async Task ProcessingToken_IsCancelledWhenWorkerStops_AndLockCanBeReacquiredAfterDisposal()
    {
        await using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        using var stopping = new CancellationTokenSource();
        var taskId = Guid.NewGuid();
        var lease = await TrendyolGoBatchProcessingLock.TryAcquireAsync(db, taskId, stopping.Token);
        Assert.NotNull(lease);
        stopping.Cancel();
        Assert.True(lease.Token.IsCancellationRequested);
        await lease.DisposeAsync();
        await using var next = await TrendyolGoBatchProcessingLock.TryAcquireAsync(db, taskId, CancellationToken.None);
        Assert.NotNull(next);
    }
}
