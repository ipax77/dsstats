using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data;
using System.Diagnostics;

namespace dsstats.ratings;

public partial class RatingService
{
    internal async Task StagePlayerReplayCounts()
    {
        var timer = Stopwatch.StartNew();
        int playersWithSharedArcadeLinks = 0;
        await using var context = await stagingContextFactory.CreateDbContextAsync();
        // The entire replacement is retryable; an interrupted attempt never increments totals.
        await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await context.Database.ExecuteWithCommandTimeoutAsync(TimeSpan.FromMinutes(20), async () =>
            {
                await PopulatePlayerReplayCounts(context);
                playersWithSharedArcadeLinks = await context.PlayerReplayCounts
                    .CountAsync(x => x.MatchedReplayCount > x.ArcadeReplayCount);
            });
            await transaction.CommitAsync();
        });
        if (playersWithSharedArcadeLinks > 0)
            logger.LogWarning("For {Players} players, matched dsstats replay counts exceed Arcade counts because stored links are not one-to-one. Preserving distinct dsstats counts.",
                playersWithSharedArcadeLinks);
        logger.LogInformation("Staged player replay counts in {Seconds} seconds", timer.Elapsed.TotalSeconds);
    }

    internal static async Task PopulatePlayerReplayCounts(StagingDsstatsContext context, CancellationToken token = default)
    {
        // Call within a transaction. Under MySQL READ COMMITTED, the single INSERT ...
        // SELECT uses a consistent nonlocking source read, without freezing ingestion
        // for the duration of the rating calculation. No rating eligibility filters apply.
        await context.PlayerReplayCounts.ExecuteDeleteAsync(token);
        var asOfUtc = DateTime.UtcNow;
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO PlayerReplayCounts_tmp
                (PlayerId, DsstatsReplayCount, ArcadeReplayCount, MatchedReplayCount, AsOfUtc, PublishedAtUtc)
            SELECT p.PlayerId, COALESCE(ds.Total, 0), COALESCE(arcade.Total, 0), COALESCE(matched.Total, 0), {0}, {1}
            FROM Players p
            LEFT JOIN (
                SELECT rp.PlayerId, COUNT(DISTINCT rp.ReplayId) AS Total
                FROM ReplayPlayers rp
                JOIN Replays r ON r.ReplayId = rp.ReplayId
                WHERE r.Gametime >= {2}
                GROUP BY rp.PlayerId
            ) ds ON ds.PlayerId = p.PlayerId
            LEFT JOIN (
                SELECT ap.PlayerId, COUNT(DISTINCT ap.ArcadeReplayId) AS Total
                FROM ArcadeReplayPlayers ap
                JOIN ArcadeReplays ar ON ar.ArcadeReplayId = ap.ArcadeReplayId
                WHERE ar.CreatedAt >= {2}
                GROUP BY ap.PlayerId
            ) arcade ON arcade.PlayerId = p.PlayerId
            LEFT JOIN (
                SELECT rp.PlayerId, COUNT(DISTINCT rp.ReplayId) AS Total
                FROM ReplayPlayers rp
                JOIN Replays r ON r.ReplayId = rp.ReplayId
                WHERE r.Gametime >= {2} AND EXISTS (
                    SELECT 1 FROM ReplayArcadeMatches m
                    JOIN ArcadeReplayPlayers ap ON ap.ArcadeReplayId = m.ArcadeReplayId
                    JOIN ArcadeReplays ar ON ar.ArcadeReplayId = m.ArcadeReplayId
                    WHERE m.ReplayId = rp.ReplayId AND ap.PlayerId = rp.PlayerId
                        AND ar.CreatedAt >= {2}
                )
                GROUP BY rp.PlayerId
            ) matched ON matched.PlayerId = p.PlayerId
            """, new object[] { asOfUtc, asOfUtc, PlayerReplayCountsDto.CoverageStartUtc }, token);

        if (await context.PlayerReplayCounts.AnyAsync(x =>
            x.DsstatsReplayCount < 0 || x.ArcadeReplayCount < 0 || x.MatchedReplayCount < 0 ||
            x.MatchedReplayCount > x.DsstatsReplayCount, token))
        {
            throw new InvalidOperationException("Invalid player replay counts; matched dsstats replays must be a subset of dsstats replays.");
        }
    }
}
