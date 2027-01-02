using dsstats.shared;
using Microsoft.Extensions.Caching.Memory;

namespace dsstats.dbServices.Stats;

// Each history snapshot has its own bounded results and in-flight calculations.
// A full result cache can decline a write, so waiters share the task directly.
internal sealed class BrawlMatrixCache
{
    private readonly MemoryCache results = new(new MemoryCacheOptions { SizeLimit = 32 });
    private readonly Dictionary<string, Calculation> pending = new();

    private sealed record Calculation(CancellationTokenSource Cancellation, Task<BrawlStatsResponse> Work)
    {
        public int Waiters;
    }

    public async Task<BrawlStatsResponse> GetAsync(string key,
        Func<CancellationToken, BrawlStatsResponse> calculate, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Calculation? load;
        lock (pending)
        {
            if (results.TryGetValue(key, out BrawlStatsResponse? hit)) return hit!;
            if (!pending.TryGetValue(key, out load))
            {
                // The first caller can leave before the other waiters finish.
                var cancellation = new CancellationTokenSource();
                load = new(cancellation, Task.Run(() => Run(key, cancellation, calculate)));
                pending.Add(key, load);
            }
            load.Waiters++;
        }

        try
        {
            return await load.Work.WaitAsync(token);
        }
        finally
        {
            lock (pending)
            {
                if (--load.Waiters == 0 && pending.GetValueOrDefault(key) == load)
                {
                    pending.Remove(key);
                    load.Cancellation.Cancel();
                }
            }
        }
    }

    private BrawlStatsResponse Run(string key, CancellationTokenSource cancellation,
        Func<CancellationToken, BrawlStatsResponse> calculate)
    {
        using (cancellation)
        {
            BrawlStatsResponse? result = null;
            try
            {
                cancellation.Token.ThrowIfCancellationRequested();
                result = calculate(cancellation.Token);
                return result;
            }
            finally
            {
                // An abandoned calculation must never publish over or remove its replacement.
                lock (pending)
                {
                    if (pending.GetValueOrDefault(key)?.Cancellation == cancellation)
                    {
                        pending.Remove(key);
                        if (result != null)
                            results.Set(key, result, new MemoryCacheEntryOptions().SetSize(1));
                    }
                }
            }
        }
    }
}
