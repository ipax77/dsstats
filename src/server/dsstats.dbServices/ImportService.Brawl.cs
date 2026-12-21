using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace dsstats.dbServices;

public partial class ImportService
{
    // EF fixes up the tracked collections. Ordinary imports make no extra queries.
    private static async Task LoadTrackedBrawls(DsstatsContext db, IEnumerable<Replay> existing, CancellationToken token)
    {
        var ids = existing.Where(r => r.GameMode == GameMode.BrawlCommanders).Select(r => r.ReplayId).ToArray();
        if (ids.Length == 0) return;
        await db.ReplayBrawlModifiers.Where(m => ids.Contains(m.ReplayId)).LoadAsync(token);
        var players = db.ReplayPlayers.Where(p => ids.Contains(p.ReplayId)).Select(p => p.ReplayPlayerId);
        await db.ReplayPlayerAuras.Where(a => players.Contains(a.ReplayPlayerId)).LoadAsync(token);
    }

    private void MergeBrawl(Replay target, Replay source)
    {
        if (target.GameMode != GameMode.BrawlCommanders || source.BrawlModifiers is not { Count: > 0 }) return;
        if (target.BrawlModifiers is { Count: > 0 }
            && !target.ModifierNames()!.SequenceEqual(source.ModifierNames()!))
        {
            logger.LogWarning("Conflicting Brawl modifiers for replay {ReplayId}", target.ReplayId);
            return;
        }

        // Check the whole roster before accepting any additional evidence. Never
        // append by name alone: two consecutive picks can be identical.
        if (target.Players.DistinctBy(p => p.PlayerId).Count() != target.Players.Count
            || source.Players.DistinctBy(p => p.PlayerId).Count() != source.Players.Count) return;
        var additions = new List<(ReplayPlayer Player, ReplayPlayer Source)>();
        foreach (var other in source.Players)
        {
            if (other.OrderedPicks() is not { } incoming) continue;
            var player = target.Players.SingleOrDefault(p => p.PlayerId == other.PlayerId);
            if (player == null) return;
            var known = player.OrderedPicks() ?? [];
            int overlap = Math.Min(known.Count, incoming.Count);
            if (!known.Take(overlap).SequenceEqual(incoming.Take(overlap)))
            {
                logger.LogWarning("Conflicting Brawl picks for replay {ReplayId}, player {PlayerId}",
                    target.ReplayId, player.PlayerId);
                return;
            }
            if (known.Count < incoming.Count) additions.Add((player, other));
        }

        if (target.BrawlModifiers is not { Count: > 0 })
            target.BrawlModifiers = source.BrawlModifiers.Select(m => new ReplayBrawlModifier
            {
                Ordinal = m.Ordinal, ModifierId = m.ModifierId, UnknownName = m.UnknownName
            }).ToList();
        foreach (var (player, other) in additions)
        {
            var rows = player.AuraPicks ??= [];
            foreach (var a in other.AuraPicks!.OrderBy(a => a.Ordinal).Skip(rows.Count))
                rows.Add(new() { Ordinal = a.Ordinal, AuraId = a.AuraId, UnknownName = a.UnknownName, GameLoop = a.GameLoop });
        }
    }

    private void MergeServerBrawl(Replay target, ReplayDto dto, Func<ToonIdRec, int> resolve)
    {
        if (dto.GameMode != GameMode.BrawlCommanders || BrawlData.Modifiers(dto) is not { } modifiers) return;
        MergeBrawl(target, new Replay
        {
            BrawlModifiers = modifiers,
            Players = dto.Players.Select(p => new ReplayPlayer
            {
                PlayerId = resolve(ToKey(p.Player.ToonId)),
                AuraPicks = BrawlData.Picks(p, dto)
            }).ToList()
        });
    }
}
