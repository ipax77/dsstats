using dsstats.db;
using dsstats.shared;
using dsstats.shared.UpgradeImpact;
using Microsoft.Extensions.Caching.Memory;
using System.Collections.Concurrent;

namespace dsstats.dbServices.Builds;

// The live version, scoring tables and per-matchup gates must have a single
// owner across request scopes and the monthly refresh job.
public sealed class UpgradeBalanceStore(IMemoryCache state)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    internal async Task<Balance> GetAsync(DsstatsContext db, CancellationToken token, bool refresh = false)
    {
        const string key = "builds-priority-balance";
        bool IsCurrent(Balance value) => !refresh &&
            state.Get<string>(key + "_checked") == value.Revision;
        if (state.Get<Balance>(key) is { } cached && IsCurrent(cached)) return cached;

        await gate.WaitAsync(token);
        try
        {
            var balance = state.Get<Balance>(key);
            if (balance != null && IsCurrent(balance)) return balance;
            return await LoadBalance(db, key, balance, token);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<Balance> LoadBalance(DsstatsContext db, string key, Balance? balance, CancellationToken token)
    {
        var units = await BuildsService.ReadRosters(db.DsUnits, token);
        // Bump Rules when scoring, replay mappings or unit normalization change.
        var revision = PilotBalance.Hash(new
        {
            Rules = 4, Units = units,
            Research = units.GroupBy(u => u.Commander).Select(g => ImpactResearch.Available(g.ToList()))
        });
        if (balance?.Revision != revision)
        {
            balance = new Balance(units, revision);
            state.Set(key, balance, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromHours(24) });
        }
        state.Set(key + "_checked", revision, TimeSpan.FromMinutes(15));
        return balance;
    }
}

internal sealed class Balance(List<ImpactUnit> units, string revision)
{
    public string Revision { get; } = revision;
    public Dictionary<Commander, PriorityRoster> Rosters { get; } = units.GroupBy(u => u.Commander)
        .ToDictionary(g => g.Key, g => new PriorityRoster(g.ToArray()));
    private readonly ConcurrentDictionary<(Commander, Commander), Lazy<PriorityScoring>> matchups = new();

    public readonly ConcurrentDictionary<(Commander, Commander, RatingType, TimePeriod), SemaphoreSlim> Reads = new();
    private long liveVersion;
    public long LiveVersion => Interlocked.Read(ref liveVersion);
    public void InvalidateLiveResults() => Interlocked.Increment(ref liveVersion);

    public PriorityScoring Matchup(Commander own, Commander enemy) =>
        matchups.GetOrAdd((own, enemy), key => new(() =>
        {
            var scoring = new PriorityScoring(Rosters[key.Item1], Rosters[key.Item2]);
            scoring.Precompute();
            return scoring;
        })).Value;
}
