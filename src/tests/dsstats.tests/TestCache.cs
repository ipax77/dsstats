using dsstats.dbServices;
using dsstats.dbServices.Builds;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

namespace dsstats.tests;

internal sealed class TestCache : IDisposable
{
    private sealed class Clock(TimeProvider time) : Microsoft.Extensions.Internal.ISystemClock
    {
        public DateTimeOffset UtcNow => time.GetUtcNow();
    }

    public TestCache(TimeProvider? time = null)
    {
        var services = new ServiceCollection();
        if (time != null)
        {
            services.AddSingleton(time);
            services.Configure<MemoryCacheOptions>(options => options.Clock = new Clock(time));
        }
        services.AddHybridCache();
        services.AddSingleton<ArcadeReplayCountCache>();
        services.AddSingleton<UpgradeBalanceStore>();
        Services = services.BuildServiceProvider();
    }

    public ServiceProvider Services { get; }
    public HybridCache Cache => Services.GetRequiredService<HybridCache>();
    public ArcadeReplayCountCache ArcadeCounts => Services.GetRequiredService<ArcadeReplayCountCache>();
    public UpgradeBalanceStore Balances => Services.GetRequiredService<UpgradeBalanceStore>();
    public void Dispose() => Services.Dispose();
}
