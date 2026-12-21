using dsstats.db;
using dsstats.shared;
using dsstats.shared.Arcade;
using Microsoft.Extensions.Logging;

namespace dsstats.dbServices;

public partial class ImportService
{
    public async Task ImportArcadeReplays(List<ArcadeReplayDto> replays, CancellationToken token = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        var batch = await ArcadeReplayImportBatch.PrepareAsync(context, replays, logger, token);
        context.ArcadeReplaySummaries.AddRange(batch.NewSummaries);
        await InsertArcadeReplays(context, batch.Missing, token);
        if (batch.SeedUpdates.Count > 0)
            await ratingService.MatchSeedUpdates([], batch.SeedUpdates, token);
        foreach (var region in replays.GroupBy(r => r.RegionId))
            logger.LogInformation("Arcade region {Region}: {Seeded}/{Total} observations seeded, {LateSeeds} late seeds, " +
                "{NewCrossings} new and {LateCrossings} late durations cross 300s",
                region.Key, region.Count(r => r.RandomSeed.HasValue), region.Count(),
                batch.DelayedSeeds.GetValueOrDefault(region.Key),
                batch.Missing.Count(r => r.RegionId == region.Key && r.DurationSeconds is { } seconds && (seconds > 300) != (r.Duration > 300)),
                batch.DelayedCrossings.GetValueOrDefault(region.Key));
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
        if (replays.Count > 0 && memoryCache is not null)
            ArcadeReplayCountCache.Invalidate(memoryCache);
    }
}
