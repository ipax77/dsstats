using System.Collections.Frozen;
using System.ComponentModel;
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
    private const string CacheKey = "units:life-cost:v2";
    private static readonly HybridCacheEntryOptions CatalogOptions = new()
    {
        Expiration = CachePolicies.Daily.Expiration,
        Flags = HybridCacheEntryFlags.DisableDistributedCache
    };

    // The entire graph is frozen, including the init-only unit records.
    [ImmutableObject(true)]
    private sealed record Catalog(FrozenDictionary<Commander, FrozenDictionary<string, DsUnitLifeCostDto>> Units);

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

        var catalog = await cache.GetOrCreateAsync(CacheKey, LoadCatalog, CatalogOptions, cancellationToken: token);
        return catalog.Units.GetValueOrDefault(commander) ?? FrozenDictionary<string, DsUnitLifeCostDto>.Empty;
    }

    private async ValueTask<Catalog> LoadCatalog(CancellationToken token)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var units = await context.DsUnits.AsNoTracking()
            .Where(u => u.Commander != Commander.Horner && u.Commander != Commander.Nova)
            .Select(u => new DsUnitLifeCostDto { Commander = u.Commander, Name = u.Name, Life = u.Life, Cost = u.Cost })
            .ToListAsync(token);

        return new Catalog(units.GroupBy(u => u.Commander).ToFrozenDictionary(
            group => group.Key,
            group => group.DistinctBy(u => u.Name, StringComparer.Ordinal)
                .ToFrozenDictionary(u => u.Name, StringComparer.Ordinal)));
    }
}
