using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

public partial class ReplayRepository
{
    internal static IQueryable<ReplayRatingDto> QueryRatings(DsstatsContext context, string replayHash)
    {
        var ids = context.ReplayIdsForHash(replayHash);
        return context.ReplayRatings
            .Where(x => ids.Contains(x.ReplayId))
            .Select(s => new ReplayRatingDto()
            {
                RatingType = s.RatingType,
                LeaverType = s.LeaverType,
                ExpectedWinProbability = s.ExpectedWinProbability,
                IsPreRating = s.IsPreRating,
                AvgRating = s.AvgRating,
                ReplayPlayerRatings = s.ReplayPlayerRatings.Select(t => new ReplayPlayerRatingDto()
                {
                    RatingType = t.RatingType,
                    RatingBefore = t.RatingBefore,
                    RatingDelta = t.RatingDelta,
                    Games = t.Games,
                    ToonId = new()
                    {
                        Realm = t.Player!.ToonId.Realm,
                        Region = t.Player.ToonId.Region,
                        Id = t.Player.ToonId.Id
                    }
                }).ToList(),
            });
    }

    public async Task<ReplayRatingDto?> GetReplayRating(string replayHash)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await QueryRatings(context, replayHash).FirstOrDefaultAsync(r => r.RatingType == RatingType.All);
    }

    public async Task<List<ReplayRatingDto>> GetReplayRatings(string replayHash, CancellationToken token = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        return await QueryRatings(context, replayHash).ToListAsync(token);
    }
}
