namespace dsstats.shared.Builder;

public sealed class BuilderValidationException(string message) : InvalidOperationException(message);

public static class BuilderValidation
{
    public static string CoverageNote(Commander commander) => commander switch
    {
        Commander.Abathur => "Apply Biomass to individual units manually.",
        Commander.Alarak => "Check Power Overwhelming stacks manually.",
        Commander.Artanis => "Apply Guardian Shell to individual units manually.",
        Commander.Karax => "Set Orbital Strike beacons manually.",
        Commander.Vorazun => "Set Dark Pylon targets manually.",
        Commander.Tychus => "Replays omit individual gear. Place one copy of an outlaw to choose gear in the editor. The fourth item requires Tier 3.",
        Commander.Dehaka => "Learned skills require available skill points. Check hero level and skills manually.",
        Commander.Nova => "Check Nova’s weapon and suit mode manually.",
        Commander.Kerrigan => "Check the active hero mode manually.",
        Commander.Mengsk => "Check Royal Guard experience manually.",
        Commander.Stetmann => "Select the power field manually.",
        _ => string.Empty
    };

    public static bool IsAutomatic(Commander commander, string unit) => (commander, unit) switch
    {
        (Commander.Stetmann, "InterceptorStetmann" or "Mecha Broodling") => true,
        (Commander.Fenix, "PurifierInterceptor" or "Interceptor") => true,
        _ => false
    };

    public static void ValidateSpawn(Commander commander, int team, SpawnDto spawn)
    {
        if (!BuilderUnitCatalog.IsSupported(commander) || team is not (1 or 2))
            throw new BuilderValidationException($"Invalid builder side or commander: {team}, {commander}.");

        List<string> errors = [];
        HashSet<(BuilderCard, char)> unique = [];
        foreach (var unit in spawn.Units)
        {
            if (IsAutomatic(commander, unit.Name)) continue;
            if (!BuilderUnitCatalog.TryGetUnit(commander, unit.Name, out var definition))
            {
                errors.Add($"{unit.Count} × {unit.Name} has no unambiguous placement");
                continue;
            }

            if (definition.Unique && (unit.Count > 1 || !unique.Add((definition.Card, definition.BuildKey))))
                errors.Add($"{unit.Count} × {definition.Name} conflicts with the one-per-build limit for this slot");

            if (unit.Positions is not { Count: > 0 } positions || positions.Count % 2 != 0
                || positions.Count / 2 != unit.Count)
            {
                errors.Add($"{unit.Name} has {unit.Positions?.Count / 2 ?? 0} positions for {unit.Count} units");
                continue;
            }

            int outside = 0;
            for (int i = 0; i < positions.Count; i += 2)
                if (!SpawnBuilderFen.TryGetCell(team, positions[i], positions[i + 1], out _)) outside++;
            if (outside > 0) errors.Add($"{outside} × {unit.Name} outside the build area");
        }
        if (commander == Commander.Fenix && unique.Contains((BuilderCard.Special, 't'))
            && unique.Count(s => s.Item1 == BuilderCard.Special) != 7)
            errors.Add("Probius requires all six champions");
        if (errors.Count > 0)
            throw new BuilderValidationException($"{commander}: {string.Join(". ", errors)}.");
    }

    public static IReadOnlyList<BuilderUpgradeDefinition> ResolveUpgrades(
        Commander commander, IReadOnlyList<UpgradeDto>? upgrades)
    {
        if (upgrades is not { Count: > 0 }) return [];
        List<BuilderUpgradeDefinition> result = [];
        HashSet<char> seen = [];
        foreach (var upgrade in upgrades.OrderBy(item => item.Gameloop))
        {
            if (!BuilderUnitCatalog.TryGetUpgrade(commander, upgrade.Name, out var definition))
            {
                if (BuilderUnitCatalog.IsCommander(commander) && !IsReplayState(commander, upgrade.Name))
                    throw new BuilderValidationException($"{commander}: unknown research {upgrade.Name}.");
                continue;
            }
            // Some purchases grant both air and ground upgrades in the same game loop.
            if (seen.Add(definition.Symbol)) result.Add(definition);
        }
        return result;
    }

    public static void ValidateResearch(Commander commander, SpawnDto spawn,
        IReadOnlyList<BuilderUpgradeDefinition> upgrades)
    {
        if (!BuilderUnitCatalog.IsCommander(commander)) return;
        var catalog = BuilderUnitCatalog.GetUpgrades(commander);
        HashSet<char> acquired = [];
        foreach (var upgrade in upgrades)
        {
            if (upgrade.GearOwner is { } owner)
            {
                // DSF1 gear identifies an outlaw type, not a specific copy.
                int count = spawn.Units.Where(unit => BuilderUnitCatalog.TryGetUnit(commander, unit.Name, out var d)
                    && d == owner).Sum(unit => unit.Count);
                if (count != 1)
                    throw new BuilderValidationException($"{upgrade.DisplayName} requires exactly one {owner.Name} in the formation.");
                continue;
            }

            // A shared button advances through its available research in card order.
            var next = catalog.FirstOrDefault(item => item.Card == upgrade.Card
                && item.BuildKey == upgrade.BuildKey && !acquired.Contains(item.Symbol));
            if (next != upgrade)
                throw new BuilderValidationException($"{commander}: {upgrade.Name} requires {next?.Name ?? "an unused research slot"}.");
            acquired.Add(upgrade.Symbol);

            // Several unit buttons turn into research only after placing the hero.
            var required = (commander, upgrade.Card) switch
            {
                (Commander.Dehaka, BuilderCard.Special) => "Dehaka",
                (Commander.Alarak, BuilderCard.Units) => "Alarak",
                (Commander.Raynor, BuilderCard.Units) => "Hyperion",
                (Commander.Kerrigan, BuilderCard.Units) => "Kerrigan",
                (Commander.Nova, BuilderCard.Units) => "Nova",
                _ => null
            };
            if (required != null && !spawn.Units.Any(unit =>
                BuilderUnitCatalog.TryGetUnit(commander, unit.Name, out var d) && d.Name == required))
                throw new BuilderValidationException($"{upgrade.Name} requires {required} in the formation.");
        }
    }

    // Tracker events for passive effects, cosmetics and hero state have no worker research button.
    private static bool IsReplayState(Commander commander, string name) =>
        name is "VanadiumPlatingController" or "VanadiumPlatingVehicles" or "VanadiumPlatingInfantry"
            or "DehakaHeroStage2" or "DehakaHeroStage3" or "DehakaChitinousPlating"
            or "DehakaScorchingBreath" or "DehakaKeenSenses"
        || commander switch
        {
            Commander.Dehaka => name.StartsWith("DehakaHeroLevel", StringComparison.Ordinal)
                || name is "DehakaPrimalWurmPlaceCost" or "DehakaTyrannozorPlaceSpikedHide",
            Commander.Kerrigan => name == "KerriganDesolateQueenActive",
            Commander.Mengsk => name == "MengskRoyalGuardXP",
            Commander.Nova => name is "NovaRifle" or "NovaTacticalStealthSuit" or "SpecOpsGhostMale"
                or "NovaPhaseReactorSuit" or "NovaShotgun",
            Commander.Raynor => name is "RaynorMercenaryMunitions" or "ShrikeTurret" or "Stimpack",
            Commander.Stetmann => name is "CommanderStetmann" or "GaryStetmannPlaceUsed",
            Commander.Tychus => name == "TychusFirstOnesontheHouseApplied",
            Commander.Vorazun => name == "VorazunStrikefromtheShadows"
                || name.StartsWith("VorazunWeapon", StringComparison.Ordinal),
            _ => false
        };
}
