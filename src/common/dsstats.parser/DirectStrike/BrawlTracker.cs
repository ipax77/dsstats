namespace Sc2DirectStrike.Parser;

internal sealed class BrawlTracker(DirectStrikeReplay replay)
{
    private int? modifierOwner;
    private int slots;
    private int? available;

    public void Observe(int loop, int playerId, string name, int count, DirectStrikePlayer? player)
    {
        if (count <= 0) return;
        if (loop == 0)
        {
            if (name == "WorkerAuraAvailable")
            {
                available ??= count;
                return;
            }
            // Global upgrades are repeated for all 16 tracker IDs. Each occurrence
            // on one ID is a distinct slot, even if its name repeats.
            if (name == "MutationCommanders" || !name.StartsWith("Mutation", StringComparison.Ordinal)
                || name.Length == 8 || (modifierOwner ??= playerId) != playerId) return;

            (replay.BrawlModifiers ??= []).Add(name[8..]);
            if (name == "MutationAura") slots++;
        }
        else if (player != null && name.Length > 4 && name.StartsWith("Aura", StringComparison.Ordinal))
        {
            (player.AuraPicks ??= []).Add(new(name[4..], loop));
        }
    }

    public void CheckAvailability()
    {
        if (available.HasValue && available != slots)
            System.Diagnostics.Trace.TraceWarning("Brawl has {0} Aura slots but reports {1} available.", slots, available);
    }
}
