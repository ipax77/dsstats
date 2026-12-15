using dsstats.dbServices;
using dsstats.shared.Arcade;
using Microsoft.Extensions.DependencyInjection;
using sc2arcade.crawler.V2;

namespace sc2arcade.crawler;

public partial class CrawlerService
{
    private async Task ImportArcadeReplays(CrawlInfo crawlInfo, List<Lobby> lobbies, CancellationToken token)
    {
        List<ArcadeReplayDto> replays = new();

        foreach (var lobby in lobbies)
        {
            token.ThrowIfCancellationRequested();
            var replay = ArcadeReplayConverter.Convert(lobby);
            if (replay != null)
            {
                replays.Add(replay);
                if (replay.RandomSeed.HasValue) crawlInfo.Seeded++;
            }
            else if (lobby.HasWinner && lobby.WinningTeam == null) crawlInfo.Errors++;
        }
        if (replays.Count == 0) return;
        using var scope = serviceProvider.CreateScope();
        var importService = scope.ServiceProvider.GetRequiredService<IImportService>();
        await importService.ImportArcadeReplays(replays, token);
        crawlInfo.Imports += replays.Count;
    }
}

public record ArcadeReplayId
{
    public ArcadeReplayId(int regionId, long bnetBucketId, long bnetRecordId)
    {
        RegionId = regionId;
        BnetBucketId = bnetBucketId;
        BnetRecordId = bnetRecordId;
    }
    public int RegionId { get; init; }
    public long BnetBucketId { get; init; }
    public long BnetRecordId { get; init; }
}
