using dsstats.db;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace dsstats.dbServices;

public sealed class ArcadeReplayCountCache(HybridCache cache)
{
    private long generation;

    // A committed import can race an older query. Even if that query completes
    // afterwards, its result belongs only to the generation it started in.
    public void Invalidate() => Interlocked.Increment(ref generation);

    public async Task<int> GetAsync(IDbContextFactory<DsstatsContext> factory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var key = $"arcade:total:{Interlocked.Read(ref generation)}";
        return await cache.GetOrCreateAsync(key, async ct =>
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            return await db.ArcadeReplays.CountAsync(ct);
        }, CachePolicies.Daily, cancellationToken: token);
    }
}
