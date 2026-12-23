using System.Collections.Frozen;
using dsstats.shared.Interfaces;
using dsstats.shared.Units;

namespace dsstats.shared;

public sealed class CatalogUnitLifeCostService : IUnitLifeCostService
{
    private static readonly FrozenDictionary<Commander, FrozenDictionary<string, DsUnitLifeCostDto>> Profiles =
        UnitCatalog.Units
            .Where(unit => unit.Key.FormId.Length == 0 && unit.Cost.HasValue && unit.Life.HasValue)
            .GroupBy(unit => unit.Key.Commander)
            .ToFrozenDictionary(group => group.Key, group => group.ToFrozenDictionary(
                unit => unit.ProfileName, unit => new DsUnitLifeCostDto
                {
                    Name = unit.ProfileName, Commander = group.Key,
                    Cost = unit.Cost!.Value, Life = unit.Life!.Value
                }, StringComparer.Ordinal));

    public Task<IReadOnlyDictionary<string, DsUnitLifeCostDto>> GetUnitLifeCosts(
        Commander commander, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyDictionary<string, DsUnitLifeCostDto>>(
            Profiles.GetValueOrDefault(commander) ?? FrozenDictionary<string, DsUnitLifeCostDto>.Empty);
    }
}
