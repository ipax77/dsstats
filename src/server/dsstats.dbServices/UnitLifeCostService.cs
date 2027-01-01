using System.Collections.Frozen;
using dsstats.db;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;

namespace dsstats.dbServices;

public sealed class UnitLifeCostService(
    IDbContextFactory<DsstatsContext> contextFactory,
    HybridCache cache) : IUnitLifeCostService
{
    private const string CacheKey = "unit_life_costs_by_commander";
    private static readonly IReadOnlyDictionary<string, DsUnitLifeCostDto> Empty = new Dictionary<string, DsUnitLifeCostDto>();

    public async Task<IReadOnlyDictionary<string, DsUnitLifeCostDto>> GetUnitLifeCosts(
        Commander commander,
        CancellationToken token = default)
    {
        // Pilot profiles can be edited between requests, including during review.
        if (commander is Commander.Horner or Commander.Nova)
        {
            await using var context = await contextFactory.CreateDbContextAsync(token);
            var current = await context.DsUnits.AsNoTracking().Where(u => u.Commander == commander)
                .Select(u => new DsUnitLifeCostDto { Commander = u.Commander, Name = u.Name, Life = u.Life, Cost = u.Cost })
                .ToListAsync(token);
            return current.DistinctBy(u => u.Name).ToFrozenDictionary(u => u.Name, StringComparer.Ordinal);
        }

        var maps = await cache.GetOrCreateAsync(CacheKey, async ct =>
        {
            await using var context = await contextFactory.CreateDbContextAsync(ct);
            var units = await context.DsUnits
                .AsNoTracking()
                .Select(unit => new DsUnitLifeCostDto
                {
                    Name = unit.Name,
                    Commander = unit.Commander,
                    Cost = unit.Cost,
                    Life = unit.Life
                })
                .ToListAsync(ct);

            return units
                .GroupBy(unit => unit.Commander)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyDictionary<string, DsUnitLifeCostDto>)group
                        .GroupBy(unit => unit.Name, StringComparer.Ordinal)
                        .Select(group => group.First())
                        .ToDictionary(unit => unit.Name, StringComparer.Ordinal));
        }, CachePolicies.Daily, cancellationToken: token);

        return maps.TryGetValue(commander, out var map)
            ? map
            : Empty;
    }
}
