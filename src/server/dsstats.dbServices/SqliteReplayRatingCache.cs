using dsstats.db;
using dsstats.shared;
using dsstats.shared.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

public sealed class SqliteReplayRatingCache(IDbContextFactory<DsstatsContext> factory) : IReplayRatingCache
{
    public async Task<CachedReplayRatings> ReadAsync(string replayHash, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var ratings = await ReplayRepository.QueryRatings(db, replayHash).ToListAsync(token);
        var complete = ratings.Count > 0 && await db.Database.SqlQuery<int>($"""
            SELECT c.ReplayId AS Value FROM DecoderRatingCollections c
            JOIN Replays r ON r.ReplayId = c.ReplayId WHERE r.ReplayHash = {replayHash}
                OR r.ReplayId = (SELECT ReplayId FROM ReplayHashAliases WHERE Hash = {replayHash})
            """).AnyAsync(token);
        return new(ratings, complete);
    }

    public async Task SaveAsync(string replayHash, List<ReplayRatingDto> ratings, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var replay = await db.ByReplayHash(replayHash).AsNoTracking().AsSplitQuery()
            .Select(r => new
            {
                r.ReplayId,
                Players = r.Players.Select(p => new { p.ReplayPlayerId, p.PlayerId, p.Player!.ToonId }).ToList()
            }).SingleOrDefaultAsync(token);
        if (replay is null)
            return;

        await db.ReplayRatings.Where(r => r.ReplayId == replay.ReplayId).ExecuteDeleteAsync(token);
        foreach (var dto in ratings)
        {
            var rating = new ReplayRating
            {
                ReplayId = replay.ReplayId,
                RatingType = dto.RatingType,
                LeaverType = dto.LeaverType,
                ExpectedWinProbability = dto.ExpectedWinProbability,
                IsPreRating = dto.IsPreRating,
                AvgRating = dto.AvgRating
            };
            foreach (var playerRating in dto.ReplayPlayerRatings)
            {
                var toon = playerRating.ToonId;
                var player = replay.Players.FirstOrDefault(p => p.ToonId.Id == toon.Id
                    && p.ToonId.Region == toon.Region && p.ToonId.Realm == toon.Realm);
                if (player is null)
                    continue;

                rating.ReplayPlayerRatings.Add(new ReplayPlayerRating
                {
                    ReplayPlayerId = player.ReplayPlayerId,
                    PlayerId = player.PlayerId,
                    RatingType = dto.RatingType,
                    RatingBefore = playerRating.RatingBefore,
                    RatingDelta = playerRating.RatingDelta,
                    Games = playerRating.Games
                });
            }
            db.ReplayRatings.Add(rating);
        }
        await db.SaveChangesAsync(token);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT OR IGNORE INTO DecoderRatingCollections (ReplayId) VALUES ({replay.ReplayId})", token);
        await transaction.CommitAsync(token);
    }
}
