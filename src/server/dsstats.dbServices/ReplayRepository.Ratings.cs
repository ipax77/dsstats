using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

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

        return QueryRatingRows(ratings).Select(r => r.Rating);
    }

    internal sealed class RatingRow
    {
        public int ReplayId { get; init; }
        public required ReplayRatingDto Rating { get; init; }
    }

    internal static IQueryable<RatingRow> QueryRatingRows(IQueryable<ReplayRating> ratings) =>
        ratings.Select(r => new RatingRow
        {
            ReplayId = r.ReplayId,
            Rating = new ReplayRatingDto
            {
                RatingType = r.RatingType,
                LeaverType = r.LeaverType,
                ExpectedWinProbability = r.ExpectedWinProbability,
                IsPreRating = r.IsPreRating,
                AvgRating = r.AvgRating,
                ReplayPlayerRatings = r.ReplayPlayerRatings
                    .Select(p => new ReplayPlayerRatingDto
                    {
                        RatingType = p.RatingType,
                        RatingBefore = p.RatingBefore,
                        RatingDelta = p.RatingDelta,
                        Games = p.Games,
                        ToonId = new()
                        {
                            Realm = p.Player!.ToonId.Realm,
                            Region = p.Player.ToonId.Region,
                            Id = p.Player.ToonId.Id
                        }
                    }).ToList()
            }
        });

    public async Task<ReplayRatingDto?> GetReplayRating(string replayHash, CancellationToken token = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        return await QueryRatings(context, replayHash)
            .FirstOrDefaultAsync(r => r.RatingType == RatingType.All, token);
    }

    public async Task<List<ReplayRatingDto>> GetReplayRatings(string replayHash, CancellationToken token = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        return await QueryRatings(context, replayHash).ToListAsync(token);
    }
}
