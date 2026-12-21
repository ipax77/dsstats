namespace dsstats.shared;

// Persisted IDs. Keep unknown catalog names on the wire and in the database.
public enum BrawlModifier : byte
{
    Unknown = 0, Accord = 1, AlphaTimeline = 2, Aura = 3, Bastion = 4, Bountiful = 5,
    Brilliance = 6, Discharge = 7, Endurance = 8, Entropy = 9, Equality = 10, Gridlock = 11,
    Hallowed = 12, HeavensDevils = 13, HillsCantina = 14, Insight = 15, KitchenSink = 16,
    LizzyBrigade = 17, Mercs = 18, RaidBoss = 19, Rescue = 20, Sap = 21, Stockpile = 22,
    Stronghold = 23, Synergy = 24, TheBestOil = 25, TychusHomebrew = 26, Unstoppable = 27,
    Void = 28, Superscan = 29
}

public enum BrawlAura : byte
{
    Unknown = 0, Air = 1, Blood = 2, Earth = 3, Fire = 4, Force = 5, Ice = 6,
    Life = 7, Shadow = 8, Storm = 9, Time = 10, Water = 11
}

public sealed record AuraPick(string Name, int GameLoop);

public readonly record struct AuraBonus(double Range = 0, int MoveSpeed = 0, int Life = 0,
    int Armor = 0, int Damage = 0, int LifeRegen = 0, int EnergyRegen = 0,
    int AttackSpeed = 0, int CooldownSpeed = 0)
{
    public static AuraBonus operator +(AuraBonus a, AuraBonus b) => new(
        a.Range + b.Range, a.MoveSpeed + b.MoveSpeed, a.Life + b.Life,
        a.Armor + b.Armor, a.Damage + b.Damage, a.LifeRegen + b.LifeRegen,
        a.EnergyRegen + b.EnergyRegen, a.AttackSpeed + b.AttackSpeed, a.CooldownSpeed + b.CooldownSpeed);
}

public static class AuraEffects
{
    // Tooltip units at Faster speed. Percentages are percentage points.
    public static AuraBonus For(string name) => name switch
    {
        "Air" => new(Range: 0.5, MoveSpeed: 1, EnergyRegen: 25),
        "Blood" => new(LifeRegen: 8),
        "Earth" => new(Armor: 2),
        "Fire" => new(Damage: 2),
        "Force" => new(Range: 1, MoveSpeed: 2),
        "Ice" => new(Life: 15, Armor: 1),
        "Life" => new(Life: 30),
        "Shadow" => new(AttackSpeed: 15),
        "Storm" => new(Damage: 1, EnergyRegen: 25),
        "Time" => new(AttackSpeed: 8, CooldownSpeed: 20),
        "Water" => new(Armor: 1, CooldownSpeed: 20),
        _ => default
    };

    public static AuraBonus Total(IEnumerable<AuraPick> picks) =>
        picks.Aggregate(default(AuraBonus), (total, pick) => total + For(pick.Name));
}
