using static dsstats.shared.BrawlModifier;

namespace dsstats.shared;

public enum BrawlModifierSource { Unavailable, Decoded, Scheduled }

public sealed record BrawlModifierSet(BrawlModifierSource Source, IReadOnlyList<string> Names)
{
    public int AuraSlots => Names.Count(name => name == nameof(BrawlModifier.Aura));
}

// Read-time only. ReplayDto.BrawlModifiers must stay raw for uploads and metadata backfills.
public static class BrawlSchedule
{
    private static readonly BrawlModifierSet Unavailable = new(BrawlModifierSource.Unavailable, []);

    public static BrawlModifierSet Resolve(ReplayDto replay, bool includeScheduled = true) =>
        Resolve(replay.GameMode, replay.BrawlModifiers, replay.RegionId,
            replay.GameStartTime ?? ReplayTiming.HeaderStart(replay.Gametime, replay.Duration, replay.RecordingDurationMs)
                ?? ReplayTiming.LegacyStart(replay.Gametime, replay.Duration, replay.WinnerTeam), includeScheduled);

    public static BrawlModifierSet Resolve(GameMode mode, IReadOnlyList<string>? decoded, int regionId,
        DateTime? gameStartTime, bool includeScheduled = true)
    {
        if (mode != GameMode.BrawlCommanders) return Unavailable;
        if (decoded is { Count: > 0 }) return new(BrawlModifierSource.Decoded, decoded);
        if (!includeScheduled || gameStartTime is not { } start || regionId is not (1 or 2)) return Unavailable;

        // Provisional reset times from decoded games. Use UTC even for unspecified database timestamps.
        var utc = ReplayEvidence.Utc(start);
        if (utc.Year is not (2025 or 2026)) return Unavailable;
        var regional = regionId == 1 ? utc.AddHours(-8) : utc;
        if (regional.Year < 2025) return Unavailable;

        // Week 1 is the short January opening. The first Friday starts week 2.
        int firstFriday = regional.Year == 2025 ? 3 : 2;
        int index = regional.DayOfYear < firstFriday ? 0 : 1 + (regional.DayOfYear - firstFriday) / 7;
        return Weeks[index];
    }

    private static BrawlModifierSet Week(params BrawlModifier[] modifiers) =>
        new(BrawlModifierSource.Scheduled, Array.AsReadOnly(Array.ConvertAll(modifiers, m => m.ToString())));

    // WeeklyBrawlMutations in map slot order. Preserve repeats. Extras like Superscan require replay evidence.
    private static readonly BrawlModifierSet[] Weeks =
    [
        Week(Bountiful, Brilliance, Bastion), // 1
        Week(Aura, Hallowed, Stronghold), // 2
        Week(Aura, KitchenSink, Accord), // 3
        Week(Stockpile, Bountiful, Synergy), // 4
        Week(Aura, Hallowed, Bountiful), // 5
        Week(Stockpile, Synergy, Discharge), // 6
        Week(HillsCantina, HeavensDevils, Mercs, AlphaTimeline), // 7
        Week(Bountiful, Bastion, Insight), // 8
        Week(Entropy, Aura, Brilliance), // 9
        Week(Aura, Aura, Aura), // 10
        Week(Bountiful, Synergy, Unstoppable, AlphaTimeline), // 11
        Week(Aura, Aura, Aura, Synergy), // 12
        Week(Aura, Hallowed, Bastion), // 13
        Week(KitchenSink, Brilliance, Aura), // 14
        Week(Mercs, Stronghold, Synergy), // 15
        Week(Bountiful, LizzyBrigade, TychusHomebrew), // 16
        Week(Equality, Hallowed, Stockpile), // 17
        Week(Bountiful, Endurance, Rescue), // 18
        Week(Aura, Hallowed, TychusHomebrew), // 19
        Week(Brilliance, Insight, Sap), // 20
        Week(Synergy, HeavensDevils, AlphaTimeline), // 21
        Week(Unstoppable, Stronghold, Bountiful), // 22
        Week(Mercs, HillsCantina, Accord), // 23
        Week(RaidBoss, Stockpile, Aura), // 24
        Week(Aura, Aura, Aura, Aura), // 25
        Week(Unstoppable, Hallowed, Aura), // 26
        Week(TheBestOil, HeavensDevils, LizzyBrigade), // 27
        Week(Aura, Discharge, Insight), // 28
        Week(BrawlModifier.Void, Rescue, Stronghold), // 29
        Week(LizzyBrigade, Unstoppable, BrawlModifier.Void), // 30
        Week(Aura, Aura, Aura, Aura, Synergy, Bastion), // 31
        Week(Aura, TychusHomebrew, Mercs), // 32
        Week(LizzyBrigade, Unstoppable, Bountiful), // 33
        Week(RaidBoss, Equality, Hallowed), // 34
        Week(Accord, Aura, Rescue), // 35
        Week(Hallowed, Stockpile, Bountiful), // 36
        Week(TychusHomebrew, Stockpile, Gridlock), // 37
        Week(TheBestOil, LizzyBrigade, BrawlModifier.Void), // 38
        Week(HillsCantina, Bountiful, Mercs), // 39
        Week(Aura, LizzyBrigade, Insight), // 40
        Week(Stronghold, Accord, Hallowed), // 41
        Week(HeavensDevils, TychusHomebrew, Stockpile), // 42
        Week(Bountiful, BrawlModifier.Void, Mercs), // 43
        Week(Discharge, Stockpile, Insight), // 44
        Week(Aura, Sap, Bastion), // 45
        Week(LizzyBrigade, Aura, Aura, Aura), // 46
        Week(Synergy, Stockpile, Stockpile, Stockpile), // 47
        Week(Aura, Aura, Aura, Aura, Aura, Aura), // 48
        Week(Mercs, TychusHomebrew, Stockpile), // 49
        Week(Synergy, Aura, Aura, Bastion), // 50
        Week(Aura, Bastion, Bountiful), // 51
        Week(Aura, Aura, Aura, Aura, Aura, Aura), // 52
        Week(Aura, Aura, Aura, Aura, Bountiful, Synergy), // 53
    ];
}
