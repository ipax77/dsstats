using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace dsstats.dbServices;

public partial class ReplayRepository
{
    internal static IQueryable<ReplayRatingDto> QueryRatings(DsstatsContext context, string replayHash) =>
        ProjectRatings(context, context.ByReplayHash(replayHash).SelectMany(r => r.Ratings));

    private static IQueryable<ReplayRatingDto> ProjectRatings(DsstatsContext context, IQueryable<ReplayRating> ratings)
    {
        // SQLite materializes the entire ReplayPlayerRatings/Players join before filtering the replay.
        if (context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
            ratings = ratings.AsSplitQuery();

        return ratings.Select(RatingProjection);
    }

    internal static readonly Expression<Func<ReplayRating, ReplayRatingDto>> RatingProjection =
        s => new ReplayRatingDto
        {
            RatingType = s.RatingType,
            LeaverType = s.LeaverType,
            ExpectedWinProbability = s.ExpectedWinProbability,
            IsPreRating = s.IsPreRating,
            AvgRating = s.AvgRating,
            ReplayPlayerRatings = s.ReplayPlayerRatings.Select(t => new ReplayPlayerRatingDto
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
        };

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
