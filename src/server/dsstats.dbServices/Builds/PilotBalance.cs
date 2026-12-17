using System.Security.Cryptography;
using System.Text.Json;
using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices.Builds;

// Published inputs are versioned with the rules. A live read can invalidate a
// publication, but must never promote new values to reviewed status.
internal sealed record PilotBalance(PilotUnit[] Units, string NotesHash)
{
    internal sealed record Publication(BalanceRevision Revision, PilotBalance Data,
        Dictionary<string, int[]> VerifiedCosts);

    internal static readonly Lazy<Publication> Current = new(() =>
    {
        using var stream = typeof(PilotBalance).Assembly.GetManifestResourceStream("horner-nova-v1.json")!;
        return JsonSerializer.Deserialize<Publication>(stream)!;
    });

    internal static string Hash<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static async Task<PilotBalance> ReadAsync(DsstatsContext context, CancellationToken token)
    {
        var units = await context.DsUnits.AsNoTracking().AsSplitQuery()
            .Where(u => u.Commander == Commander.Horner || u.Commander == Commander.Nova)
            .Include(u => u.Weapons).ThenInclude(w => w.BonusDamages)
            .Include(u => u.Abilities)
            .Include(u => u.Upgrades)
            .ToListAsync(token);

        var notes = await context.PatchNotes.AsNoTracking()
            .Where(n => n.Commander == Commander.Horner || n.Commander == Commander.Nova
                || n.Commander == Commander.None || n.Commander == Commander.Terran)
            .Select(n => new { n.Commander, n.PublishedAtUtc, n.Content })
            .ToListAsync(token);

        return new(units.OrderBy(u => u.Commander).ThenBy(u => u.Name, StringComparer.Ordinal)
            .Select(u => new PilotUnit(u.Commander, u.Name, u.Cost, u.Life, u.Shields, u.Armor,
                u.UnitType, u.MovementType,
                u.Weapons.OrderBy(w => w.Name, StringComparer.Ordinal)
                    .Select(w => new PilotWeapon(w.Name, w.Damage, w.DamagePerUpgrade, w.Attacks, w.CanTarget,
                        w.BonusDamages.OrderBy(b => b.UnitType)
                            .Select(b => new PilotBonus(b.UnitType, b.Damage, b.PerUpgrade)).ToArray())).ToArray(),
                u.Upgrades.OrderBy(x => x.Upgrade, StringComparer.Ordinal)
                    .Select(x => new PilotUpgrade(x.Upgrade, x.Cost, x.RequiredTier, x.Description)).ToArray(),
                u.Abilities.OrderBy(x => x.Name, StringComparer.Ordinal)
                    .Select(x => new PilotAbility(x.Name, x.Requirements, x.Description)).ToArray())).ToArray(),
            Hash(notes.OrderBy(n => n.Commander).ThenBy(n => n.PublishedAtUtc)
                .ThenBy(n => n.Content, StringComparer.Ordinal)));
    }
}

internal sealed record PilotUnit(Commander Commander, string Name, int Cost, int Life, int Shields, int Armor,
    DsUnitType Attributes, WeaponTarget Movement, PilotWeapon[] Weapons, PilotUpgrade[] Upgrades, PilotAbility[] Abilities);
internal sealed record PilotWeapon(string Name, int Damage, int Scaling, int Hits, WeaponTarget Targets, PilotBonus[] Bonuses);
internal sealed record PilotBonus(DsUnitType Attribute, int Damage, int Scaling);
internal sealed record PilotUpgrade(string Name, int Cost, int Tier, string Description);
internal sealed record PilotAbility(string Name, string Requirements, string Description);
