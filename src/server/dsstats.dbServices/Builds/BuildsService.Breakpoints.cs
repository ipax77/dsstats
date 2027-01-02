using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Text.Json.Serialization;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    internal PilotBalance.Publication Publication { get; init; } = PilotBalance.Current.Value;

    private async Task<(PilotBalance Data, BalanceRevision Revision, string Key)> ReadBalance(
        DsstatsContext context, CancellationToken token)
    {
        var live = await PilotBalance.ReadAsync(context, token);
        var revision = Publication.Revision;
        string? reason = revision.ReviewReason;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (revision.EffectiveFrom > today || revision.EffectiveUntil <= today || revision.Rules != VolleyCalculator.Rules)
            reason = "The published balance or calculation rules are out of date.";
        else if (live.NotesHash != Publication.Data.NotesHash)
            reason = "Patch notes changed since review.";
        else if (PilotBalance.Hash(live.Units) != PilotBalance.Hash(Publication.Data.Units))
            reason = "Unit, weapon, ability or upgrade data changed since review.";

        revision = revision with { ReviewReason = reason };
        var key = PilotBalance.Hash(new { live, revision, VolleyCalculator.Rules, Publication.VerifiedCosts });
        return (live, revision, key);
    }

    public async Task<UpgradeBreakpointResponse> GetUpgradeBreakpoints(
        UpgradeBreakpointRequest request, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var builds = request.Builds;
        if (!UpgradeBreakpointRequest.Supports(builds.Interest, builds.Versus))
            return new() { Exclusions = ["Breakpoints cover Horner vs Nova only."] };
        if (request.EnemyLevel is < 0 or > 3 || !Enum.IsDefined(request.Direction)
            || builds.Breakpoint is < Breakpoint.Min5 or > Breakpoint.All)
            return new() { Exclusions = ["Invalid scenario or snapshot."] };

        builds = NormalizeRequest(builds);
        request = request with { Builds = builds };
        var period = Data.GetTimePeriodInfo(builds.TimePeriod);
        await using var db = await contextFactory.CreateDbContextAsync(token);
        var balance = await ReadBalance(db, token);
        var sampleKey = $"paired_{builds.GetMemKey()}_{balance.Key}";
        var settings = thresholds ?? new BreakpointThresholds();
        var scenarioKey = $"{sampleKey}_{request.Direction}_{request.EnemyLevel}_{PilotBalance.Hash(settings)}";
        return await cache.GetOrCreateAsync(scenarioKey, async ct =>
        {
            var sample = await cache.GetOrCreateAsync(sampleKey, async sampleToken =>
            {
                await using var context = await contextFactory.CreateDbContextAsync(sampleToken);
                return await LoadSample(context, builds, period, sampleToken);
            }, CachePolicies.LocalDaily, cancellationToken: ct);
            ct.ThrowIfCancellationRequested();
            return PilotMatchups.Calculate(request, period, sample, balance.Data, balance.Revision,
                Publication.VerifiedCosts, settings);
        }, CachePolicies.Stats, cancellationToken: token);
    }

    private static async Task<PairedSampleSnapshot> LoadSample(DsstatsContext db, BuildsRequest request,
        TimePeriodInfo period, CancellationToken token)
    {
        int cutoff = GetBreakpointSeconds(request.Breakpoint);
        const string reactor = "HornerSovereignBattlecruiserOverchargedReactor";
        var selected = MatchingRatings(request, period, db).Select(r => r.ReplayPlayer!);
        var pairs = await (
            from own in selected
            join enemy in db.ReplayPlayers on own.ReplayId equals enemy.ReplayId
            where own.GamePos >= 1 && own.GamePos <= 6
                && enemy.GamePos == (own.GamePos <= 3 ? own.GamePos + 3 : own.GamePos - 3)
                && enemy.Race == request.Versus && enemy.OppRace == request.Interest
                && enemy.TeamId != own.TeamId
                && !db.ReplayPlayers.Any(p => p.ReplayId == own.ReplayId
                    && (p.GamePos == own.GamePos || p.GamePos == enemy.GamePos)
                    && p.ReplayPlayerId != own.ReplayPlayerId && p.ReplayPlayerId != enemy.ReplayPlayerId)
                && own.Spawns.Count(s => s.Breakpoint == request.Breakpoint) == 1
                && enemy.Spawns.Count(s => s.Breakpoint == request.Breakpoint) == 1
            from ours in own.Spawns
            from theirs in enemy.Spawns
            where ours.Breakpoint == request.Breakpoint && theirs.Breakpoint == request.Breakpoint
            select new
            {
                own.ReplayId, Own = ours.SpawnId, Enemy = theirs.SpawnId,
                Reactor = request.Interest == Commander.Horner
                    ? own.Upgrades.Any(u => u.Gameloop <= cutoff && u.Upgrade!.Name == reactor)
                    : enemy.Upgrades.Any(u => u.Gameloop <= cutoff && u.Upgrade!.Name == reactor)
            }).Distinct().ToListAsync(token);

        var sample = new PairedSampleBuilder();
        foreach (var batch in pairs.Chunk(400))
        {
            var ids = batch.SelectMany(p => new[] { p.Own, p.Enemy }).ToArray();
            var units = await db.SpawnUnits.AsNoTracking()
                .Where(u => ids.Contains(u.SpawnId) && u.Count > 0 && u.Unit!.Name != "")
                .Select(u => new { u.SpawnId, u.Unit!.Name, u.Count }).ToListAsync(token);
            var rosters = units.GroupBy(u => u.SpawnId).ToDictionary(g => g.Key,
                g => g.GroupBy(u => u.Name).ToDictionary(x => x.Key, x => x.Sum(u => (long)u.Count)));

            foreach (var pair in batch)
            {
                if (!rosters.TryGetValue(pair.Own, out var own) || !rosters.TryGetValue(pair.Enemy, out var enemy))
                    continue;

                sample.Count++;
                sample.Replays.Add(pair.ReplayId);
                foreach (var (name, count) in own)
                    sample.Own[name] = sample.Own.GetValueOrDefault(name) + count;
                foreach (var (name, count) in enemy)
                    sample.Enemy[name] = sample.Enemy.GetValueOrDefault(name) + count;

                foreach (var a in own.Keys)
                foreach (var b in enemy.Keys)
                {
                    if (!sample.Pairs.TryGetValue((a, b), out var exposure))
                        sample.Pairs[(a, b)] = exposure = new();
                    exposure.Count++;
                    exposure.Replays.Add(pair.ReplayId);
                    if (pair.Reactor) exposure.Reactor++;
                }
            }
        }
        return sample.Snapshot();
    }
}

internal sealed class PairedSampleBuilder
{
    internal sealed class PairExposure
    {
        public int Count;
        public int Reactor;
        public HashSet<int> Replays { get; } = [];
    }

    public int Count;
    public HashSet<int> Replays { get; } = [];
    public Dictionary<string, long> Own { get; } = [];
    public Dictionary<string, long> Enemy { get; } = [];
    public Dictionary<(string Own, string Enemy), PairExposure> Pairs { get; } = [];

    // Keep insertion order for the public matchup list. Replay IDs are already distinct.
    public PairedSampleSnapshot Snapshot() => new(Count, [.. Replays],
        Own.ToFrozenDictionary(StringComparer.Ordinal), Enemy.ToFrozenDictionary(StringComparer.Ordinal),
        Pairs.Select(p => new ExposureRow(p.Key.Own, p.Key.Enemy, p.Value.Count,
            p.Value.Reactor, [.. p.Value.Replays])).ToImmutableArray());
}

internal readonly record struct ExposureRow(string Own, string Enemy, int Count, int Reactor, ImmutableArray<int> Replays);

// LocalDaily shares the snapshot by reference. Keep only the count in the sizing payload.
[ImmutableObject(true)]
internal sealed record PairedSampleSnapshot(int Count,
    [property: JsonIgnore] ImmutableArray<int> Replays,
    [property: JsonIgnore] FrozenDictionary<string, long> Own,
    [property: JsonIgnore] FrozenDictionary<string, long> Enemy,
    [property: JsonIgnore] ImmutableArray<ExposureRow> Pairs);
