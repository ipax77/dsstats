using dsstats.shared;
using dsstats.shared.Units;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    public async Task<List<DsUnitListDto>> GetUnits(DsUnitsRequest request)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var units = context.DsUnits.AsQueryable();

        if (request.Commander != Commander.None)
        {
            units = units.Where(x => x.Commander == request.Commander);
        }

        if (!string.IsNullOrEmpty(request.Search))
        {
            units = units.Where(x => x.Name.Contains(request.Search));
        }

        return await units
            .Select(s => new DsUnitListDto()
            {
                DsUnitId = s.DsUnitId,
                Name = s.Name,
                Commander = s.Commander,
                Life = s.Life,
                Cost = s.Cost,
                UnitType = s.UnitType,
            })
            .ToListAsync();
    }

    public async Task<DsUnitDto> GetUnit(int dsUnitId, CancellationToken token = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var unit = await context.DsUnits
            .Where(x => x.DsUnitId == dsUnitId)
            .Select(s => new DsUnitDto()
            {
                Name = s.Name,
                Commander = s.Commander,
                Tier = s.Tier,
                Cost = s.Cost,
                Life = s.Life,
                Shields = s.Shields,
                Speed = s.Speed,
                Armor = s.Armor,
                ShieldArmor = s.ShieldArmor,
                StartingEnergy = s.StartingEnergy,
                MaxEnergy = s.MaxEnergy,
                HealthRegen = s.HealthRegen,
                EnergyRegen = s.EnergyRegen,
                UnitType = s.UnitType,
                MovementType = s.MovementType,
                Weapons = s.Weapons.OrderBy(o => o.Name).Select(t => new DsWeaponDto()
                {
                    Name = t.Name,
                    Range = t.Range,
                    AttackSpeed = t.AttackSpeed,
                    Attacks = t.Attacks,
                    CanTarget = t.CanTarget,
                    Damage = t.Damage,
                    DamagePerUpgrade = t.DamagePerUpgrade,
                    BonusDamages = t.BonusDamages.Select(u => new BonusDamageDto()
                    {
                        UnitType = u.UnitType,
                        Damage = u.Damage,
                        PerUpgrade = u.PerUpgrade,
                    }).ToList()
                }).ToList(),
                Abilities = s.Abilities.OrderBy(o => o.Name).Select(v => new DsAbilityDto()
                {
                    Name = v.Name,
                    Commander = v.Commander,
                    Requirements = v.Requirements,
                    Cooldown = v.Cooldown,
                    GlobalTimer = v.GlobalTimer,
                    EnergyCost = v.EnergyCost,
                    CastRange = v.CastRange,
                    AoeRadius = v.AoeRadius,
                    AbilityTarget = v.AbilityTarget,
                    Description = v.Description,
                }).ToList(),
                Upgrades = s.Upgrades.OrderBy(o => o.Upgrade).Select(w => new DsUpgradeDto()
                {
                    Upgrade = w.Upgrade,
                    Commander = w.Commander,
                    Cost = w.Cost,
                    RequiredTier = w.RequiredTier,
                    Description = w.Description,
                }).ToList()
            })
            .FirstOrDefaultAsync(token);

        return unit ?? new();
    }

    // Keep the cache in raw counts. Merge only aliases of the same form before
    // dividing by the full commander sample (including builds without this unit).
    private static List<BuildUnit> ComposeUnits(List<BuildUnit> raw, Commander commander, int samples)
    {
        var groups = raw.GroupBy(row =>
        {
            var unit = UnitCatalog.Resolve(row.RawName, commander);
            return (unit.GroupId, unit.Key.FormId, Ambiguous: unit.Ambiguous ? row.RawName : null);
        });
        return groups.Select(group =>
        {
            var first = group.First();
            return new BuildUnit
            {
                RawName = first.RawName,
                Name = first.RawName,
                Count = Math.Round(group.Sum(row => row.Count) / Math.Max(1, samples), 2)
            };
        }).OrderByDescending(unit => unit.Count).ToList();
    }

    public async Task SetBuildResponseLifeAndCost(
        BuildsResponse buildResponse,
        Commander cmdr,
        CancellationToken token = default)
    {
        var unitLifeCosts = await _unitLifeCostService.GetUnitLifeCosts(cmdr, token);

        foreach (var buildUnit in buildResponse.Units)
        {
            var raw = buildUnit.RawName.Length > 0 ? buildUnit.RawName : buildUnit.Name;
            var unit = UnitCatalog.Resolve(raw, cmdr);
            buildUnit.Form = unit.Form;
            buildUnit.Name = unit.Ambiguous ? raw : unit.DisplayName;
            if (!unitLifeCosts.TryGetValue(unit.ProfileName, out var unitLifeCost))
            {
                buildUnit.HasProfile = false;
                buildUnit.Life = buildUnit.Cost = 0;
                continue;
            }

            buildUnit.HasProfile = true;
            buildUnit.Life = Math.Round(unitLifeCost.Life * buildUnit.Count, 2);
            buildUnit.Cost = Math.Round(unitLifeCost.Cost * buildUnit.Count, 2);
        }
    }
}

