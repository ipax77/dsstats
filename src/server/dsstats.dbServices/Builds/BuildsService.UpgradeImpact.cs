using dsstats.shared.UpgradeImpact;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    public async Task<List<ImpactUnit>> GetUpgradeImpactRosters(UpgradeImpactRequest request,
        CancellationToken token = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        return await context.DsUnits.AsSplitQuery()
            .Where(u => u.Commander == request.Attacker || u.Commander == request.Defender)
            .OrderBy(u => u.Name).ThenBy(u => u.DsUnitId)
            .Select(u => new ImpactUnit(u.DsUnitId, u.Commander, u.Name, u.Life, u.Armor,
                u.Shields, u.ShieldArmor, u.UnitType, u.MovementType,
                u.Weapons.OrderBy(w => w.Name).ThenBy(w => w.DsWeaponId)
                    .Select(w => new ImpactWeapon(w.DsWeaponId, w.Name, w.Attacks, w.CanTarget,
                        w.Damage, w.DamagePerUpgrade,
                        w.BonusDamages.Select(b => new ImpactBonus(b.UnitType, b.Damage, b.PerUpgrade))
                            .ToList())
                    {
                        IntervalSeconds = ToIntervalSeconds(w.AttackSpeed)
                    }).ToList())
            {
                UpgradeNames = u.Upgrades.Select(upgrade => upgrade.Upgrade).ToList()
            })
            .ToListAsync(token);
    }

    // Convert the stored single in .NET so providers don't widen it to a double before casting.
    private static decimal ToIntervalSeconds(float seconds) => (decimal)seconds;
}
