using dsstats.db;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;

namespace dsstats.dbServices.Builds;

public partial class BuildsService(
    IDbContextFactory<DsstatsContext> contextFactory,
    HybridCache cache,
    UpgradeBalanceStore balances,
    IUnitLifeCostService unitLifeCostService,
    BreakpointThresholds? thresholds = null,
    TimeProvider? clock = null,
    ILogger<BuildsService>? logger = null) : IBuildsService
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly IUnitLifeCostService _unitLifeCostService = unitLifeCostService;
    private const string VanadiumPlatingControllerUpgrade = "VanadiumPlatingController";
    private const int AnecdotalTimingThreshold = 10;

    public async Task<BuildsResponse> GetBuildResponse(BuildsRequest request, CancellationToken token = default)
    {
        request = NormalizeRequest(request);
        try
        {
            // Cache raw replay observations only. Apply life and cost on a fresh
            // copy so a balance edit never leaves a stale derived composition.
            var memKey = $"{request.GetMemKey()}_spawn_{request.WithSpawnInfo}";
            var raw = await cache.GetOrCreateAsync(memKey, async ct =>
            {
                await using var context = await contextFactory.CreateDbContextAsync(ct);
                var response = await CreateBuildsResponse(request, context, ct);
                if (request.WithSpawnInfo)
                {
                    response.Replays = await GetBuildReplays(request, context, ct);
                }
                return response;
            }, CachePolicies.Daily, cancellationToken: token);
            var result = new BuildsResponse
            {
                Stats = raw.Stats,
                Replays = raw.Replays,
                SampleReplay = raw.SampleReplay,
                Units = ComposeUnits(raw.Units, request.Interest, raw.Stats.CmdrCount)
            };
            await SetBuildResponseLifeAndCost(result, request.Interest, token);
            return result;
        }
        catch (OperationCanceledException)
        {
            return new BuildsResponse();
        }
    }

    public async Task<List<BuildUpgradeTimingDto>> GetUpgradeTimings(BuildsRequest request, bool includeAnecdotal = false, CancellationToken token = default)
    {
        request = NormalizeRequest(request);
        var memKey = $"{request.GetMemKey()}_upgrade_timing_{includeAnecdotal}";
        try
        {
            return await cache.GetOrCreateAsync(memKey, async ct =>
            {
                await using var context = await contextFactory.CreateDbContextAsync(ct);
                var timeInfo = Data.GetTimePeriodInfo(request.TimePeriod);
                if (timeInfo is null)
                {
                    return [];
                }

                return await CreateUpgradeTimings(request, timeInfo, includeAnecdotal, context, ct);
            }, CachePolicies.Daily, cancellationToken: token);
        }
        catch (OperationCanceledException)
        {
            return [];
        }
    }

    public async Task<List<BuildGasTimingDto>> GetGasTimings(BuildsRequest request, bool includeAnecdotal = false, CancellationToken token = default)
    {
        request = NormalizeRequest(request);
        var memKey = $"{request.GetMemKey()}_gas_timing_{includeAnecdotal}";
        try
        {
            return await cache.GetOrCreateAsync(memKey, async ct =>
            {
                await using var context = await contextFactory.CreateDbContextAsync(ct);
                var timeInfo = Data.GetTimePeriodInfo(request.TimePeriod);
                if (timeInfo is null)
                {
                    return [];
                }

                return await CreateGasTimings(request, timeInfo, includeAnecdotal, context, ct);
            }, CachePolicies.Daily, cancellationToken: token);
        }
        catch (OperationCanceledException)
        {
            return [];
        }
    }

    private static BuildsRequest NormalizeRequest(BuildsRequest request)
    {
        request.Players ??= [];
        request.TimePeriod = Data.NormalizeBasicTimePeriod(request.TimePeriod);
        var snapshot = request.Snapshot();
        // The build queries use only IDs. Detach the mutable player objects as well as the list.
        for (int i = 0; i < snapshot.Players.Count; i++)
            snapshot.Players[i] = new PlayerDto { PlayerId = snapshot.Players[i].PlayerId };
        return snapshot;
    }

    private async Task<BuildsResponse> CreateBuildsResponse(BuildsRequest request, DsstatsContext context, CancellationToken token)
    {
        var timeInfo = Data.GetTimePeriodInfo(request.TimePeriod);
        if (timeInfo is null)
        {
            return new();
        }

        var unitsquery = from rating in MatchingRatings(request, timeInfo, context)
                         from sp in rating.ReplayPlayer!.Spawns
                         where sp.Breakpoint == request.Breakpoint
                         from su in sp.Units
                         group su by new { su.UnitId, su.Unit!.Name } into g
                         select new
                         {
                             g.Key.UnitId,
                             g.Key.Name,
                             UnitCount = g.Sum(s => s.Count),
                         };
        var result = await unitsquery
            .OrderByDescending(o => o.UnitCount)
            .ThenBy(o => o.Name)
            .ToListAsync(token);

        var buildStats = await CreateBuildStats(request, timeInfo, context, token);

        var response = new BuildsResponse()
        {
            Stats = buildStats,
            Units = result.Select(s => new BuildUnit()
            {
                RawName = s.Name,
                Name = s.Name,
                Count = s.UnitCount
            }).ToList()
        };
        return response;
    }

    private async Task<BuildStats> CreateBuildStats(BuildsRequest request, TimePeriodInfo timeInfo, DsstatsContext context, CancellationToken token)
    {
        var query = from rpr in MatchingRatings(request, timeInfo, context)
                    let rp = rpr.ReplayPlayer!
                    let r = rp.Replay!
                    from sp in rp.Spawns
                    where sp.Breakpoint == request.Breakpoint
                    group new { r, rp, rpr, sp } by sp.Breakpoint into g
                    select new BuildStats()
                    {
                        Count = g.Select(s => s.r.ReplayId).Distinct().Count(),
                        CmdrCount = g.Count(),
                        Winrate = Math.Round(100.0 * g.Sum(x => x.rp.Result == PlayerResult.Win ? 1 : 0) / g.Count(), 2),
                        AvgGain = Math.Round(g.Average(x => x.rpr.RatingDelta), 2),
                        Duration = Math.Round(g.Average(x => x.r.Duration), 2),
                        Gas = Math.Round(g.Average(x => x.sp.GasCount), 2),
                        Upgrades = Math.Round(g.Average(x => x.sp.UpgradeSpent), 2)
                    };

        var buildCounts = await query.FirstOrDefaultAsync(token);
        return buildCounts ?? new();
    }

    private static async Task<List<BuildUpgradeTimingDto>> CreateUpgradeTimings(
        BuildsRequest request,
        TimePeriodInfo timeInfo,
        bool includeAnecdotal,
        DsstatsContext context,
        CancellationToken token)
    {
        var matchingReplayPlayers = GetMatchingBuildReplayPlayers(request, timeInfo, context);
        var cmdrCount = await matchingReplayPlayers.CountAsync(token);
        if (cmdrCount == 0)
        {
            return [];
        }

        var maxUpgradeSecond = GetBreakpointSeconds(request.Breakpoint);
        var groupedQuery = from rp in matchingReplayPlayers
                           from upgrade in rp.Upgrades
                           where upgrade.Gameloop <= maxUpgradeSecond
                           && !upgrade.Upgrade!.Name.StartsWith("PlayerState")
                           && upgrade.Upgrade.Name != VanadiumPlatingControllerUpgrade
                           group upgrade by upgrade.Upgrade!.Name into g
                           select new
                           {
                               Upgrade = g.Key,
                               AverageTimeSeconds = Math.Round(g.Average(x => x.Gameloop), 2),
                               Count = g.Count()
                           };

        if (!includeAnecdotal)
        {
            groupedQuery = groupedQuery.Where(x => x.Count >= AnecdotalTimingThreshold);
        }

        var query = groupedQuery
            .OrderBy(x => x.AverageTimeSeconds)
            .ThenByDescending(x => x.Count)
            .Select(x => new BuildUpgradeTimingDto()
            {
                Upgrade = x.Upgrade,
                AverageTimeSeconds = x.AverageTimeSeconds,
                Count = x.Count,
                UsagePercent = Math.Round(100.0 * x.Count / cmdrCount, 2)
            });

        return await query.ToListAsync(token);
    }

    private static async Task<List<BuildGasTimingDto>> CreateGasTimings(
        BuildsRequest request,
        TimePeriodInfo timeInfo,
        bool includeAnecdotal,
        DsstatsContext context,
        CancellationToken token)
    {
        var matchingReplayPlayers = GetMatchingBuildReplayPlayers(request, timeInfo, context);
        var cmdrCount = await matchingReplayPlayers.CountAsync(token);
        if (cmdrCount == 0)
        {
            return [];
        }

        var maxGasSecond = GetBreakpointSeconds(request.Breakpoint);
        var refineryTimings = await matchingReplayPlayers
            .Select(x => x.Refineries)
            .ToListAsync(token);

        Dictionary<int, GasTimingAccumulator> timings = [];
        foreach (var refineries in refineryTimings)
        {
            var gas = 0;
            foreach (var refinerySecond in refineries.Order())
            {
                if (refinerySecond > maxGasSecond)
                {
                    break;
                }

                gas++;
                ref var timing = ref CollectionsMarshal.GetValueRefOrAddDefault(timings, gas, out _);
                timing.Count++;
                timing.TotalSeconds += refinerySecond;
            }
        }

        return timings
            .Where(x => includeAnecdotal || x.Value.Count >= AnecdotalTimingThreshold)
            .OrderBy(x => x.Key)
            .Select(x => new BuildGasTimingDto()
            {
                Gas = x.Key,
                AverageTimeSeconds = Math.Round(x.Value.TotalSeconds / (double)x.Value.Count, 2),
                Count = x.Value.Count,
                UsagePercent = Math.Round(100.0 * x.Value.Count / cmdrCount, 2)
            })
            .ToList();
    }

    private static IQueryable<ReplayPlayer> GetMatchingBuildReplayPlayers(
        BuildsRequest request,
        TimePeriodInfo timeInfo,
        DsstatsContext context)
    {
        return MatchingRatings(request, timeInfo, context)
            .Select(rating => rating.ReplayPlayer!)
            .Where(player => player.Spawns.Any(spawn => spawn.Breakpoint == request.Breakpoint));
    }

    private static IQueryable<ReplayPlayerRating> MatchingRatings(
        BuildsRequest request, TimePeriodInfo period, DsstatsContext context)
    {
        var ids = request.Players.Select(p => p.PlayerId).Distinct().ToArray();
        var players = ids.Length != 0;
        return from rating in context.ReplayPlayerRatings.AsNoTracking()
               let rr = rating.ReplayRating!
               let rp = rating.ReplayPlayer!
               where rating.RatingType == request.RatingType && rr.RatingType == request.RatingType
                  && rr.ReplayId == rp.ReplayId && (request.WithLeavers || rr.LeaverType == LeaverType.None)
                  && rp.Replay!.Gametime >= period.Start && (!period.HasEnd || rp.Replay.Gametime < period.End)
                  && rp.Race == request.Interest && (request.Versus == Commander.None || rp.OppRace == request.Versus)
                  && (!players || ids.Contains(rp.PlayerId))
                  && (request.FromRating <= Data.MinBuildRating || rating.RatingBefore >= request.FromRating)
                  && (request.ToRating >= Data.MaxBuildRating || rating.RatingBefore <= request.ToRating)
               select rating;
    }

    private static int GetBreakpointSeconds(Breakpoint breakpoint)
    {
        return breakpoint switch
        {
            Breakpoint.Min5 => 5 * 60,
            Breakpoint.Min10 => 10 * 60,
            Breakpoint.Min15 => 15 * 60,
            _ => int.MaxValue
        };
    }

    private struct GasTimingAccumulator
    {
        public int Count;
        public long TotalSeconds;
    }
}
