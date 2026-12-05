using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

public partial class PlayerService
{
    private static async Task<PlayerReplayCountsDto?> GetReplayCounts(
        int playerId, DsstatsContext context, CancellationToken token)
    {
        var counts = await context.PlayerReplayCounts.AsNoTracking()
            .TagWith("PlayerOverview: persisted replay counts")
            .FirstOrDefaultAsync(x => x.PlayerId == playerId, token);

        return counts is null ? null : new()
        {
            DsstatsReplayCount = counts.DsstatsReplayCount,
            ArcadeReplayCount = counts.ArcadeReplayCount,
            MatchedReplayCount = counts.MatchedReplayCount,
            // MySQL datetime values do not carry a DateTimeKind.
            AsOfUtc = DateTime.SpecifyKind(counts.AsOfUtc, DateTimeKind.Utc),
            PublishedAtUtc = DateTime.SpecifyKind(counts.PublishedAtUtc, DateTimeKind.Utc)
        };
    }
}
