using dsstats.shared;
using dsstats.shared.Units;

namespace dsstats.dbServices.Builds;

internal static class PilotMatchups
{
    private sealed record Mode(string Weapon, string Form, string? Review = null, string? Prerequisite = null);

    // Keep an explicit allowlist. Most database weapons have no record of
    // activation, minimum damage, armor bypass or how tagged scaling works.
    private static Mode[] Modes(PilotUnit unit, string raw) => (unit.Commander, unit.Name, UnitCatalog.Resolve(raw, unit.Commander).Key.FormId) switch
    {
        (Commander.Horner, "Sovereign Battlecruiser", _) =>
        [
            new("Mini Yamato Gun", "Reactor enabled", Prerequisite: "Overcharged Reactor"),
            new("ATX Laser Battery", "Reactor disabled")
        ],
        (Commander.Horner, "Deimos Viking", "assault") =>
            [new("Gatling Cannon", "Assault · ground", "Game data indicates one direct hit. The unit table lists two. Piercing excluded.")],
        (Commander.Horner, "Deimos Viking", "fighter") =>
            [new("Lanzer Torpedos", "Fighter · air")],
        (Commander.Horner, "Strike Fighter", _) =>
            [new("Precision Strike", "One direct strike", "Game data suggests armor bypass and no weapon scaling, unlike the stored profile. No Napalm Payload.")],
        (Commander.Nova, "Strike Goliath", _) => [new("Autocannon", "Ground attack")],
        _ => []
    };

    private static string? Line(PilotUnit unit) => (unit.Commander, unit.Name) switch
    {
        (Commander.Horner, "Hellion" or "Hellbat" or "Reaper" or "Widow Mine" or "Deimos Viking"
            or "Sovereign Battlecruiser" or "Strike Fighter") => "Horner",
        (Commander.Nova, "Elite Marine" or "Marauder Commando" or "Spec Ops Ghost") => "Infantry",
        (Commander.Nova, "Nova") => "Hero",
        (Commander.Nova, "Strike Goliath" or "Heavy Siege Tank" or "Raid Liberator" or "Hellbat Ranger"
            or "Covert Banshee" or "Raven Type-II") => "Vehicle/ship",
        _ => null
    };

    internal static UpgradeBreakpointResponse Calculate(UpgradeBreakpointRequest request, TimePeriodInfo period,
        PairedSample sample, PilotBalance data, BalanceRevision revision, Dictionary<string, int[]> costs,
        BreakpointThresholds settings)
    {
        var builds = request.Builds;
        bool offense = request.Direction == UpgradeDirection.Weapons;
        var coverage = revision.ValidatedFrom ?? revision.EffectiveFrom;
        bool historical = coverage is null || DateOnly.FromDateTime(period.Start) < coverage;
        var result = new UpgradeBreakpointResponse
        {
            Revision = revision, Thresholds = settings, ReplayPeriod = period.Name, Historical = historical,
            EligiblePairs = sample.Count, DistinctReplays = sample.Replays.Count,
            Assumptions = "Full base HP, +1 armor per level. All hits land on one target. No healing, buffs, burns, splash or extra attacks."
        };
        var profiles = data.Units.GroupBy(u => (u.Commander, u.Name))
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
        PilotUnit? Resolve(Commander commander, string raw) =>
            profiles.GetValueOrDefault((commander, UnitCatalog.Resolve(raw, commander).ProfileName));
        var ownCosts = sample.Own.ToDictionary(p => p.Key, p => p.Value * (double)(Resolve(builds.Interest, p.Key)?.Cost ?? 0));
        var enemyCosts = sample.Enemy.ToDictionary(p => p.Key, p => p.Value * (double)(Resolve(builds.Versus, p.Key)?.Cost ?? 0));
        var total = ownCosts.Values.Sum() + enemyCosts.Values.Sum();
        var exclusions = new HashSet<string>();

        foreach (var ((ownRaw, enemyRaw), observed) in sample.Pairs)
        {
            var own = Resolve(builds.Interest, ownRaw);
            var enemy = Resolve(builds.Versus, enemyRaw);
            if (own is null || enemy is null)
            {
                exclusions.Add($"Missing or ambiguous profile for {(own is null ? ownRaw : enemyRaw)}.");
                continue;
            }

            var attacker = offense ? own : enemy;
            var target = offense ? enemy : own;
            var raw = offense ? ownRaw : enemyRaw;
            var modes = Modes(attacker, raw);
            if (modes.Length == 0)
            {
                exclusions.Add($"No reviewed weapon or combat form for {raw}.");
                continue;
            }
            if (target.Name == "Nova" && (!offense || request.EnemyLevel != 0))
            {
                exclusions.Add("Nova has no confirmed armor upgrade line. Only base armor is modeled.");
                continue;
            }
            if (Line(target) is null || (target.Commander == Commander.Horner &&
                target.Name is not ("Hellion" or "Hellbat" or "Reaper" or "Widow Mine")))
            {
                exclusions.Add($"Unsupported target or upgrade line for {target.Name}.");
                continue;
            }

            foreach (var mode in modes)
            {
                var weapons = attacker.Weapons.Where(w => w.Name == mode.Weapon
                    || (mode.Weapon == "Precision Strike" && w.Name == "Percision Strike")).ToArray();
                if (weapons.Length != 1 || (mode.Prerequisite != null &&
                    !attacker.Upgrades.Any(u => u.Name == mode.Prerequisite))
                    || (mode.Weapon == "Precision Strike" && !attacker.Abilities.Any(a => a.Name == mode.Weapon)))
                {
                    exclusions.Add($"Missing or ambiguous weapon, ability or research for {mode.Weapon}.");
                    continue;
                }

                var weapon = weapons[0];
                var bonuses = weapon.Bonuses.Where(b => (b.Attribute & target.Attributes) != 0).ToArray();
                if (bonuses.Length > 1 || (bonuses.Length > 0 && mode.Weapon != "Lanzer Torpedos")
                    || (weapon.Bonuses.Length > 0 && target.Attributes == DsUnitType.None))
                {
                    exclusions.Add($"Unresolved bonuses for {mode.Weapon} against {target.Name}.");
                    continue;
                }
                var bonus = bonuses.SingleOrDefault();
                var movement = target.Name == "Reaper" && target.Movement.HasFlag(WeaponTarget.Ground)
                    ? WeaponTarget.Ground : target.Movement;
                var profile = new AttackProfile(bonus?.Damage ?? weapon.Damage, bonus?.Scaling ?? weapon.Scaling,
                    weapon.Hits, weapon.Targets, target.Life, target.Armor, movement, target.Shields);
                // The game catalog conflicts with the original database estimates.
                // Keep these direct-hit scenarios separate and unranked pending play tests.
                profile = mode.Weapon switch
                {
                    "Precision Strike" => profile with { Scaling = 0, IgnoresArmor = true },
                    "Gatling Cannon" => profile with { Hits = 1 },
                    _ => profile
                };
                var (levels, exclusion) = VolleyCalculator.Calculate(profile, request.Direction, request.EnemyLevel);
                if (exclusion != null)
                {
                    exclusions.Add($"{mode.Weapon} against {target.Name} · {exclusion}");
                    continue;
                }

                double exposure = sample.Count == 0 ? 0 : (double)observed.Count / sample.Count;
                double share = total == 0 ? 0 : (ownCosts[ownRaw] + enemyCosts[enemyRaw]) / total;
                string? review = mode.Review ?? revision.ReviewReason;
                if (target.Name == "Nova") review ??= "Hero armor upgrade eligibility needs confirmation.";
                if (historical) review ??= "Balance dates cannot be matched to these builds.";
                bool limited = sample.Count == 0 || observed.Replays.Count < settings.MinimumReplays;
                var evidence = review != null ? BreakpointEvidence.NeedsReview
                    : limited ? BreakpointEvidence.LimitedData : BreakpointEvidence.Verified;
                var reason = review ?? (limited ? $"Requires {settings.MinimumReplays} distinct replays and a usable sample."
                    : "Direct damage checked against the pilot balance data.");
                string line = $"{Line(own)} {request.Direction}";
                string opposing = $"{Line(enemy)} {(offense ? "Armor" : "Weapons")}";
                string form = mode.Form + (target.Name switch
                {
                    "Reaper" => " · grounded Reaper",
                    "Widow Mine" => " · detected mine",
                    _ => ""
                });
                var changes = VolleyCalculator.Compare(levels, request.Direction, exposure, evidence, settings,
                    revision.ReviewReason == null ? costs.GetValueOrDefault(line) : null);
                result.Matchups.Add(new(ownRaw, enemyRaw, own.Name, enemy.Name, mode.Weapon, form, line, opposing,
                    mode.Prerequisite, revision.ReviewReason == null
                        ? attacker.Upgrades.FirstOrDefault(u => u.Name == mode.Prerequisite)?.Cost : null,
                    mode.Prerequisite == null ? null : observed.Reactor,
                    target.Life, target.Armor, profile.Hits, observed.Count, observed.Replays.Count,
                    exposure, share, evidence, reason, levels, changes));
            }
        }
        result.Exclusions.AddRange(exclusions.Order(StringComparer.Ordinal));
        return result;
    }
}
