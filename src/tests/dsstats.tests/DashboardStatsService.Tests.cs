using dsstats.dbServices.Stats;
using dsstats.db;
using dsstats.shared;
using dsstats.shared.Upload;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace dsstats.tests;

[TestClass]
public sealed class DashboardStatsServiceTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [TestMethod]
    public async Task CancellingAllWaitersCancelsTheSharedLoadAndAllowsRetry()
    {
        using var caching = new TestCache();
        var factory = new Mock<IDbContextFactory<DsstatsContext>>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loads = 0;
        factory.Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken ct) =>
            {
                if (Interlocked.Increment(ref loads) == 1)
                {
                    started.SetResult();
                    try { await Task.Delay(TimeSpan.FromSeconds(10), ct); }
                    finally { stopped.TrySetResult(); }
                }
                throw new InvalidOperationException("Retried");
            });
        var service = new DashboardStatsService(factory.Object, caching.Cache);
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var a = service.GetDashboardStatsAsync(first.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var b = service.GetDashboardStatsAsync(second.Token);
        first.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => a);
        Assert.IsFalse(stopped.Task.IsCompleted);
        second.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => b);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.GetDashboardStatsAsync());
        Assert.AreEqual(2, loads);
    }

    [TestMethod]
    public async Task ConcurrentScopesShareOneLoadUntilExpiryAndCanCancelIndividually()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var capture = new PlayerProfileTests.QueryCapture();
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseSqlite(connection).AddInterceptors(capture).Options;
        await using var db = new DsstatsContext(options);
        await db.Database.EnsureCreatedAsync();
        capture.Commands.Clear();

        var clock = new Clock();
        using var caching = new TestCache(clock);
        using var first = caching.Services.CreateScope();
        using var second = caching.Services.CreateScope();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new Mock<IDbContextFactory<DsstatsContext>>();
        factory.Setup(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken ct) =>
            {
                started.TrySetResult();
                await resume.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                return new DsstatsContext(options);
            });

        DashboardStatsService Service(IServiceScope scope) =>
            ActivatorUtilities.CreateInstance<DashboardStatsService>(scope.ServiceProvider, factory.Object);
        using var caller = new CancellationTokenSource();
        var cancelled = Service(first).GetDashboardStatsAsync(caller.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var waiting = Service(second).GetDashboardStatsAsync();
        caller.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
        resume.SetResult();
        var result = await waiting;
        var reads = capture.Commands.Count;
        Assert.IsTrue(reads > 0);
        clock.Now = clock.Now.AddMinutes(59);
        Assert.AreEqual(result.Total, (await Service(first).GetDashboardStatsAsync()).Total);
        Assert.AreEqual(reads, capture.Commands.Count);
        clock.Now = clock.Now.AddMinutes(1);
        await Service(second).GetDashboardStatsAsync();
        Assert.AreEqual(2 * reads, capture.Commands.Count);
        factory.Verify(x => x.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [TestMethod]
    public async Task GetDashboardStatsAsync_GroupsPersistedClientAndApiSources()
    {
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DsstatsContext>()
            .UseSqlite(connection)
            .Options;
        await using (var context = new DsstatsContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.UploadJobs.AddRange(
                new UploadJob
                {
                    Version = "ser3.1.2",
                    DecoderSource = ReplayDecoderSource.Service,
                    DecoderVersion = "3.1.2",
                    CreatedAt = DateTime.UtcNow,
                },
                new UploadJob
                {
                    Version = "myds3.1.1",
                    DecoderSource = ReplayDecoderSource.MyDsstats,
                    DecoderVersion = "3.1.1",
                    CreatedAt = DateTime.UtcNow,
                });
            context.ReplayUploadJobs.Add(new ReplayUploadJob
            {
                Guid = Guid.NewGuid(),
                Version = "api3.1.0",
                DecoderSource = ReplayDecoderSource.Api,
                DecoderVersion = "3.1.0",
                CreatedAt = DateTime.UtcNow,
            });
            await context.SaveChangesAsync();
        }

        using var cache = new TestCache();
        var service = new DashboardStatsService(new TestDbContextFactory<DsstatsContext>(options), cache.Cache);
        var response = await service.GetDashboardStatsAsync();

        Assert.AreEqual(3, response.Uploads);
        AssertUploadSource(response.UploadStats, "service", 1, ("3.1.2", 1));
        AssertUploadSource(response.UploadStats, "mydsstats", 1, ("3.1.1", 1));
        AssertUploadSource(response.UploadStats, "api", 1, ("3.1.0", 1));
    }

    [TestMethod]
    public void NormalizeUploadStats_GroupsKnownUploadSources()
    {
        var stats = DashboardStatsService.NormalizeUploadStats(
        [
            ("myds1.9", 2),
            ("ser3.0.6", 3),
            ("ma3.7", 4),
            ("api3.1.0", 5),
        ]);

        AssertUploadSource(stats, "mydsstats", 2, ("1.9", 2));
        AssertUploadSource(stats, "service", 3, ("3.0.6", 3));
        AssertUploadSource(stats, "maui", 4, ("3.7", 4));
        AssertUploadSource(stats, "api", 5, ("3.1.0", 5));
    }

    [TestMethod]
    public void NormalizeUploadStats_CountsLegacyAndUnknownVersionsAsMaui()
    {
        var stats = DashboardStatsService.NormalizeUploadStats(
        [
            ("3.0.3", 5),
            ((string?)null, 2),
            ("", 3),
            ("other-client", 7),
        ]);

        var maui = AssertUploadSource(
            stats,
            "maui",
            17,
            ("other-client", 7),
            ("3.0.3", 5),
            ("unknown", 5));
        Assert.AreEqual(3, maui.Versions.Count);
    }

    [TestMethod]
    public void NormalizeUploadStats_MergesNormalizedVersions()
    {
        var stats = DashboardStatsService.NormalizeUploadStats(
        [
            ("ma3.7", 4),
            ("MA3.7", 6),
            ("myds", 1),
            ("ser ", 2),
        ]);

        AssertUploadSource(stats, "maui", 10, ("3.7", 10));
        AssertUploadSource(stats, "mydsstats", 1, ("unknown", 1));
        AssertUploadSource(stats, "service", 2, ("unknown", 2));
        Assert.AreEqual(13, stats.Sum(x => x.Count));
    }

    [TestMethod]
    public void NormalizeUploadStats_PrefersPersistedDecoderFields()
    {
        var stats = DashboardStatsService.NormalizeUploadStats(
        [
            (ReplayDecoderSource.Service, "3.1.2", "ma9.9.9", 4),
            (ReplayDecoderSource.Api, "3.1.0", (string?)null, 3),
            ((ReplayDecoderSource?)null, (string?)null, "myds3.1.1", 2),
        ]);

        AssertUploadSource(stats, "service", 4, ("3.1.2", 4));
        AssertUploadSource(stats, "api", 3, ("3.1.0", 3));
        AssertUploadSource(stats, "mydsstats", 2, ("3.1.1", 2));
    }

    private static DashboardUploadSourceStats AssertUploadSource(
        List<DashboardUploadSourceStats> stats,
        string source,
        int count,
        params (string Version, int Count)[] versions)
    {
        var sourceStats = stats.Single(x => x.Source == source);
        Assert.AreEqual(count, sourceStats.Count);

        foreach (var (version, versionCount) in versions)
        {
            var versionStats = sourceStats.Versions.Single(x => x.Version == version);
            Assert.AreEqual(versionCount, versionStats.Count);
        }

        return sourceStats;
    }
}
