using dsstats.db;
using dsstats.shared;
using dsstats.shared.Arcade;

namespace dsstats.dbServices;

public partial class ImportService
{
    public async Task ImportArcadeReplays(List<ArcadeReplayDto> replays, CancellationToken token = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var batch = await ArcadeReplayImportBatch.PrepareAsync(context, replays, token);
        context.ArcadeReplayS2gsHashes.AddRange(batch.MissingHashes);
        await InsertArcadeReplays(context, batch.Missing, token);
    }

    public async Task ImportArcadeReplaysRaw(List<ArcadeReplayDto> replays)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        await InsertArcadeReplays(context, replays, CancellationToken.None);
    }

    private async Task InsertArcadeReplays(DsstatsContext context, List<ArcadeReplayDto> replays, CancellationToken token)
    {
        if (replays.Count > 0)
        {
            Init();
            Dictionary<ToonIdRec, string> players = [];
            foreach (var player in replays.SelectMany(s => s.Players))
            {
                var toon = player.Player.ToonId;
                players[new(toon.Region, toon.Realm, toon.Id)] = player.Player.Name;
            }

            await CreatePlayerIds(players);
            context.ArcadeReplays.AddRange(replays.Select(r => r.ToEntity(toonIdPlayerIdDict)));
        }
        await context.SaveChangesAsync(token);
    }
}
