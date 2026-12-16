using dsstats.db;
using dsstats.shared;
using dsstats.shared.Arcade;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

public partial class ImportService
{
    // Stage definitions once per winning batch. A rollback must never publish
    // generated IDs into the long-lived importer dictionaries.
    private async Task<BatchDefinitions> PrepareDefinitions(DsstatsContext db, List<Game> games, CancellationToken token)
    {
        BatchDefinitions pending = new(this);
        foreach (var game in games.Where(g => g.Upgrade != null))
        {
            foreach (var p in game.Upgrade!.Import.Replay.Players)
            {
                var key = ToKey(p.Player.ToonId);
                if (!toonIdPlayerIdDict.ContainsKey(key) && !pending.Players.ContainsKey(key))
                {
                    var player = p.Player.ToEntity();
                    player.Name = p.Name;
                    pending.Players.Add(key, player);
                }
                foreach (var u in p.Upgrades)
                    if (!upgradeNameIdDict.ContainsKey(u.Name)) pending.Upgrades.TryAdd(u.Name, new() { Name = u.Name });
                foreach (var unit in p.Spawns.SelectMany(s => s.Units))
                    if (!unitNameIdDict.ContainsKey(unit.Name)) pending.Units.TryAdd(unit.Name, new() { Name = unit.Name });
            }
        }
        if (pending.Players.Count + pending.Upgrades.Count + pending.Units.Count > 0)
        {
            // The process cache can predate a competing worker's commit. Recheck
            // misses under the identity lock before allocating player IDs.
            foreach (var group in pending.Players.Keys.GroupBy(t => (t.Region, t.Realm)))
            {
                var ids = group.Select(t => t.Id).ToArray();
                var found = await db.Players.AsNoTracking().Where(p => p.ToonId.Region == group.Key.Region
                    && p.ToonId.Realm == group.Key.Realm && ids.Contains(p.ToonId.Id)).ToListAsync(token);
                foreach (var player in found)
                    pending.Players[new(player.ToonId.Region, player.ToonId.Realm, player.ToonId.Id)] = player;
            }
            db.Players.AddRange(pending.Players.Values.Where(p => p.PlayerId == 0));
            db.Upgrades.AddRange(pending.Upgrades.Values);
            db.Units.AddRange(pending.Units.Values);
            await db.SaveChangesAsync(token);
        }
        return pending;
    }

    private sealed class BatchDefinitions(ImportService owner)
    {
        public Dictionary<ToonIdRec, Player> Players { get; } = [];
        public Dictionary<string, Upgrade> Upgrades { get; } = [];
        public Dictionary<string, Unit> Units { get; } = [];

        public int PlayerId(ToonIdRec key) => Players.TryGetValue(key, out var p)
            ? p.PlayerId : owner.toonIdPlayerIdDict[key].PlayerId;

        public void Resolve(Replay replay)
        {
            foreach (var player in replay.Players)
            {
                var toon = player.Player!.ToonId;
                player.PlayerId = PlayerId(new(toon.Region, toon.Realm, toon.Id));
                player.Player = null;
                foreach (var u in player.Upgrades)
                {
                    var name = u.Upgrade!.Name;
                    u.UpgradeId = Upgrades.TryGetValue(name, out var pending) ? pending.UpgradeId : owner.upgradeNameIdDict[name];
                    u.Upgrade = null;
                }
                foreach (var u in player.Spawns.SelectMany(s => s.Units))
                {
                    var name = u.Unit!.Name;
                    u.UnitId = Units.TryGetValue(name, out var pending) ? pending.UnitId : owner.unitNameIdDict[name];
                    u.Unit = null;
                }
            }
        }

        public void Publish()
        {
            foreach (var (key, p) in Players) owner.toonIdPlayerIdDict[key] = new(p.PlayerId, p.Name);
            lock (owner.unitLock)
                foreach (var (key, u) in Units) owner.unitNameIdDict[key] = u.UnitId;
            lock (owner.upgradeLock)
                foreach (var (key, u) in Upgrades) owner.upgradeNameIdDict[key] = u.UpgradeId;
        }
    }
}
