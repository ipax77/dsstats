using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.db;

public static class BrawlData
{
    private static bool IsName(string? name) => name is { Length: > 0 and <= 80 }
        && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static T Id<T>(string name) where T : struct, Enum =>
        Enum.TryParse<T>(name, out var value) && Enum.IsDefined(value) ? value : default;

    public static List<ReplayBrawlModifier>? Modifiers(ReplayDto dto)
    {
        if (dto.GameMode != GameMode.BrawlCommanders || dto.BrawlModifiers is not { Count: > 0 and <= 32 } names
            || names.Any(n => !IsName(n) || n == "Commanders")) return null;

        return names.Select((name, i) =>
        {
            var id = Id<BrawlModifier>(name);
            return new ReplayBrawlModifier { Ordinal = i, ModifierId = id,
                UnknownName = id == BrawlModifier.Unknown ? name : null };
        }).ToList();
    }

    public static List<ReplayPlayerAura>? Picks(ReplayPlayerDto player, ReplayDto dto)
    {
        if (dto.GameMode != GameMode.BrawlCommanders || player.AuraPicks is not { Count: > 0 and <= 32 } picks
            || dto.BrawlModifiers is not { Count: > 0 and <= 32 } names
            || names.Any(n => !IsName(n) || n == "Commanders")) return null;

        int previous = 0;
        foreach (var pick in picks)
        {
            if (pick is null || !IsName(pick.Name) || pick.GameLoop <= 0 || pick.GameLoop < previous
                || pick.GameLoop > (dto.Duration + 2L) * 22.4) return null;
            previous = pick.GameLoop;
        }
        return picks.Select((pick, i) =>
        {
            var id = Id<BrawlAura>(pick.Name);
            return new ReplayPlayerAura { Ordinal = i, GameLoop = pick.GameLoop, AuraId = id,
                UnknownName = id == BrawlAura.Unknown ? pick.Name : null };
        }).ToList();
    }

    public static List<string>? ModifierNames(this Replay replay) =>
        replay.BrawlModifiers is { Count: > 0 } rows ? rows.OrderBy(x => x.Ordinal).Select(x => x.Name).ToList() : null;

    public static List<AuraPick>? OrderedPicks(this ReplayPlayer player) =>
        player.AuraPicks is { Count: > 0 } rows
            ? rows.OrderBy(x => x.Ordinal).Select(x => new AuraPick(x.Name, x.GameLoop)).ToList() : null;

    // Detached detail/upload reads. Avoid adding joins to the main replay queries.
    public static async Task LoadBrawlAsync(this DsstatsContext db, IEnumerable<Replay> replays, CancellationToken token)
    {
        var brawls = replays.Where(r => r.GameMode == GameMode.BrawlCommanders).ToArray();
        if (brawls.Length == 0) return;
        var ids = brawls.Select(r => r.ReplayId).ToArray();
        var modifiers = await db.ReplayBrawlModifiers.AsNoTracking().Where(m => ids.Contains(m.ReplayId)).ToListAsync(token);
        var byReplay = modifiers.ToLookup(x => x.ReplayId);
        foreach (var replay in brawls) replay.BrawlModifiers = byReplay[replay.ReplayId].ToList();
        if (modifiers.Count == 0) return;
        var players = brawls.SelectMany(r => r.Players).ToArray();
        var playerIds = players.Select(p => p.ReplayPlayerId).ToArray();
        var picks = await db.ReplayPlayerAuras.AsNoTracking().Where(a => playerIds.Contains(a.ReplayPlayerId)).ToListAsync(token);
        var byPlayer = picks.ToLookup(x => x.ReplayPlayerId);
        foreach (var player in players) player.AuraPicks = byPlayer[player.ReplayPlayerId].ToList();
    }
}
