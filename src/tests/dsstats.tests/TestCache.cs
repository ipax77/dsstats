using dsstats.dbServices;
using dsstats.dbServices.Builds;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace dsstats.tests;

internal sealed class TestCache : IDisposable
{
    private sealed class Clock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }

    private readonly Mock<ILogger> logger = new();

    public TestCache(TimeProvider? time = null, int? maximumPayloadBytes = null)
    {
        var services = new ServiceCollection();
        if (time != null)
        {
            services.AddSingleton(time);
            services.Configure<MemoryCacheOptions>(options => options.Clock = new Clock(time));
        }
        // A failed size check can still yield a local hit for immutable values.
        // Capture the error independently of database read counts.
        logger.Setup(l => l.IsEnabled(LogLevel.Error)).Returns(true);
        services.AddSingleton(Mock.Of<ILoggerFactory>(f => f.CreateLogger(It.IsAny<string>()) == logger.Object));
        if (maximumPayloadBytes is int limit)
            services.Configure<HybridCacheOptions>(options => options.MaximumPayloadBytes = limit);
        services.AddHybridCache();
        services.AddSingleton<ArcadeReplayCountCache>();
        services.AddSingleton<UpgradeBalanceStore>();
        Services = services.BuildServiceProvider();
    }

    public ServiceProvider Services { get; }
    public HybridCache Cache => Services.GetRequiredService<HybridCache>();
    public ArcadeReplayCountCache ArcadeCounts => Services.GetRequiredService<ArcadeReplayCountCache>();
    public UpgradeBalanceStore Balances => Services.GetRequiredService<UpgradeBalanceStore>();

    public void AssertNoCacheErrors() => logger.Verify(l => l.Log(
        LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
        It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Never);

    public void Dispose() => Services.Dispose();
}
