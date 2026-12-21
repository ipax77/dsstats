using dsstats.db;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace dsstats.dbServices;

internal static class ArcadeReplayCountCache
{
    private static readonly Lock Gate = new();
    private const string Key = "ArcadeReplays.Total";

    public static Task<int> GetAsync(IMemoryCache cache, IDbContextFactory<DsstatsContext> factory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (Gate)
        {
            if (!cache.TryGetValue(Key, out Task<int>? count) || count is null || count.IsFaulted || count.IsCanceled)
            {
                // Publish the task before awaiting it. A committed import can evict an in-flight
                // count without its eventual completion putting the old value back in the cache.
                count = CountAsync(factory);
                cache.Set(Key, count, TimeSpan.FromDays(1));
            }

            return count.WaitAsync(token);
        }
    }

    public static void Invalidate(IMemoryCache cache)
    {
        lock (Gate)
            cache.Remove(Key);
    }

    private static async Task<int> CountAsync(IDbContextFactory<DsstatsContext> factory)
    {
        // Each caller can cancel its own wait without cancelling the shared query.
        await using var db = await factory.CreateDbContextAsync(CancellationToken.None);
        return await db.ArcadeReplays.CountAsync(CancellationToken.None);
    }
}
