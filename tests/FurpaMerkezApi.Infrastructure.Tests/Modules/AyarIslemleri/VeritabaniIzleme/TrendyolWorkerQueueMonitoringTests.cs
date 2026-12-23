using FurpaMerkezApi.Application.Abstractions.Time;
using FurpaMerkezApi.Domain.Entities;
using FurpaMerkezApi.Infrastructure.Modules.AyarIslemleri.VeritabaniIzleme;
using FurpaMerkezApi.Infrastructure.Modules.EntegrasyonIslemleri.TrendyolGo;
using FurpaMerkezApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace FurpaMerkezApi.Infrastructure.Tests.Modules.AyarIslemleri.VeritabaniIzleme;

public sealed class TrendyolWorkerQueueMonitoringTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueueQueries_TranslateToNarrowSqlWithoutPayloads(bool isPos)
    {
        using var db = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>()
            .UseSqlServer("Server=localhost;Database=MonitoringSqlShape;Integrated Security=true;TrustServerCertificate=true")
            .Options);
        var query = TrendyolGoWorkerQueueMonitoring.BuildQueueQuery(db, isPos);
        var countsSql = TrendyolGoWorkerQueueMonitoring.BuildCountsQuery(query).ToQueryString();
        var failureSql = query.Where(x => x.Failed).OrderByDescending(x => x.CompletedAtUtc ?? x.CreatedAtUtc)
            .Take(1).ToQueryString();
        Assert.Contains("COUNT", countsSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MIN", countsSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("payload", countsSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("payload", failureSql, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sample_CountsFailedAndRetryingJobsWithoutTreatingSuccessfulPollAsBusinessSuccess(bool isPos)
    {
        var now = DateTime.UtcNow;
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<AuthDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddSingleton<IOptionsMonitor<TrendyolGoOptions>>(new Options());
        services.AddScoped<TrendyolGoRuntimeSettingsProvider>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        if (isPos)
        {
            var retry = new TrendyolGoBranchPosPriceSyncTask(Guid.NewGuid(), 100, 116, "[]", now);
            retry.ScheduleRetry("Baglanti yok", now.AddMinutes(5));
            var failed = new TrendyolGoBranchPosPriceSyncTask(Guid.NewGuid(), 101, 117, "[]", now);
            failed.MarkFailed("Erisim reddedildi", now);
            var done = new TrendyolGoBranchPosPriceSyncTask(Guid.NewGuid(), 102, 118, "[]", now);
            done.MarkSucceeded(now);
            db.TrendyolGoBranchPosPriceSyncTasks.AddRange(retry, failed, done);
        }
        else
        {
            var retry = new TrendyolGoBatchFollowUpTask(Guid.NewGuid(), default, "batch1", 100, 116, "{}", now);
            retry.ScheduleRetry("Servis hatasi", now.AddMinutes(1));
            var failed = new TrendyolGoBatchFollowUpTask(Guid.NewGuid(), default, "batch2", 101, 117, "{}", now);
            failed.MarkPartiallySucceeded("Kismi tamamlandi", "Bir urun reddedildi", now);
            var done = new TrendyolGoBatchFollowUpTask(Guid.NewGuid(), default, "batch3", 102, 118, "{}", now);
            done.MarkSucceeded("Tamamlandi", now);
            db.TrendyolGoBatchFollowUpTasks.AddRange(retry, failed, done);
        }
        await db.SaveChangesAsync();
        var monitor = new WorkerRuntimeMonitor(new Clock(now));
        monitor.Register("test", "Test", true, TimeSpan.FromMinutes(1));
        monitor.ReportSuccess("test", "Dongu tamamlandi");
        await TrendyolGoWorkerQueueMonitoring.SampleAsync(provider.GetRequiredService<IServiceScopeFactory>(),
            monitor, "test", isPos, CancellationToken.None);
        var worker = Assert.Single(monitor.GetSnapshot().Workers);
        Assert.Equal(1, worker.QueuedCount);
        Assert.Equal(2, worker.UnresolvedFailureCount);
        Assert.Equal("Degraded", worker.Status);
        Assert.NotNull(worker.LastFailedJob);
        Assert.True(worker.QueueMetricsAvailable);
    }

    private sealed class Clock(DateTime now) : IClock { public DateTime UtcNow => now; }
    private sealed class Options : IOptionsMonitor<TrendyolGoOptions>
    {
        public TrendyolGoOptions CurrentValue { get; } = new()
        {
            ManagementStorageEnabled = false,
            BranchPosPriceSync = new() { Enabled = true }
        };
        public TrendyolGoOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<TrendyolGoOptions, string?> listener) => null;
    }
}
