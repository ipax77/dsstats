using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace dsstats.dbServices;

public partial class ReplayRepository
{
    public async Task<ReplayDetails?> GetArcadeReplayDetails(string replayHash)
    {
        if (!int.TryParse(replayHash, out var arcadeReplayId))
        {
            return null;
        }
        ;
        await using var context = await contextFactory.CreateDbContextAsync();
        var replay = await context.ArcadeReplays
            .Include(i => i.Players)
                .ThenInclude(i => i.Player)
            .AsSplitQuery()
            .FirstOrDefaultAsync(f => f.ArcadeReplayId == arcadeReplayId);

        if (replay is null)
        {
            return null;
        }

        var replayRating = await context.ArcadeReplayRatings
            .Where(x => x.ArcadeReplayId == arcadeReplayId)
            .FirstOrDefaultAsync();


        return new()
        {
            Replay = replay.ToDto(),
            ReplayRatings = replayRating == null ? [] : [
                new ReplayRatingDto
                {
                    RatingType = RatingType.All,
                    LeaverType = LeaverType.None,
                    ExpectedWinProbability = replayRating.ExpectedWinProbability / 100.0,
                    AvgRating = replayRating.AvgRating,
                    ReplayPlayerRatings = GetReplayPlayerRatings(replay, replayRating),
                }
            ],
        };
    }

    private static List<ReplayPlayerRatingDto> GetReplayPlayerRatings(ArcadeReplay replay, ArcadeReplayRating? replayRating)
    {
        if (replayRating == null)
        {
            return [];
        }
        var ratings = new List<ReplayPlayerRatingDto>();
        if (replayRating.PlayerRatings.Length >= replay.Players.Count &&
            replayRating.PlayerRatingDeltas.Length >= replay.Players.Count)
        {
            foreach (var item in replay.Players.OrderBy(o => o.SlotNumber).Select((s, index) => new { s, index }))
            {
                var playerRating = new ReplayPlayerRatingDto
                {
                    RatingType = RatingType.All,
                    RatingBefore = replayRating.PlayerRatings[item.index],
                    RatingDelta = replayRating.PlayerRatingDeltas[item.index],
                    ToonId = item.s.Player!.ToDto().ToonId,
                };
                ratings.Add(playerRating);
            }
        }
        return ratings;
    }

    public async Task<List<ReplayListDto>> GetArcadeReplays(ArcadeReplaysRequest request, CancellationToken token = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(token);
        try
        {
            long skip = ((long)request.Page - 1) * request.PageSize + request.Skip;
            if (skip < 0 || skip > int.MaxValue || request.Take <= 0)
                return [];

            // Page the indexed keys first so deep offsets don't load every skipped replay.
            var pageIds = GetOrderedArcadeReplays(FilterArcadeReplays(context, request), request)
                .Skip((int)skip)
                .Take(request.Take)
                .Select(r => r.ArcadeReplayId);

            // Only project team slots and the two rating values shown in the list.
            // ArcadeReplayId is not unique in the ratings index, so take at most one rating per replay.
            var query = from id in pageIds
                        join replay in context.ArcadeReplays on id equals replay.ArcadeReplayId
                        let ratingId = context.ArcadeReplayRatings
                            .Where(r => r.ArcadeReplayId == replay.ArcadeReplayId)
                            .Min(r => (int?)r.ArcadeReplayRatingId)
                        join rating in context.ArcadeReplayRatings on ratingId equals rating.ArcadeReplayRatingId into ratings
                        from rating in ratings.DefaultIfEmpty()
                        select new ReplayList
                        {
                            ReplayHash = replay.ArcadeReplayId.ToString(),
                            GameTime = replay.CreatedAt,
                            GameMode = replay.GameMode,
                            Duration = replay.Duration,
                            WinnerTeam = replay.WinnerTeam,
                            Players = replay.Players.Select(p => new ReplayPlayerList { Team = p.Team }).ToList(),
                            Exp2Win = rating == null ? null : rating.ExpectedWinProbability / 100.0,
                            AvgRating = rating == null ? null : rating.AvgRating,
                        };

            var list = await query.AsSingleQuery().ToListAsync(token);
            return list.Select(s => s.GetDto()).ToList();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogError("Error getting arcade replays: {error}", ex.Message);
        }
        return [];
    }

    public async Task<int> GetArcadeReplaysCount(ArcadeReplaysRequest request, CancellationToken token = default)
    {
        try
        {
            if (arcadeCounts is not null && string.IsNullOrWhiteSpace(request.Name))
                return await arcadeCounts.GetAsync(contextFactory, token);

            await using var context = await contextFactory.CreateDbContextAsync(token);
            return await FilterArcadeReplays(context, request).CountAsync(token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.LogError("Error getting arcade replays count: {error}", ex.Message);
        }
        return 0;
    }

    private static IQueryable<ArcadeReplay> FilterArcadeReplays(DsstatsContext context, ArcadeReplaysRequest request)
    {
        var query = context.ArcadeReplays.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            var names = request.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var name in names)
            {
                query = query.Where(x => x.Players.Any(p => p.Player!.Name.Contains(name)));
            }
        }

        return query;
    }

    private static IOrderedQueryable<ArcadeReplay> GetOrderedArcadeReplays(IQueryable<ArcadeReplay> query, ArcadeReplaysRequest request)
    {
        // The CreatedAt ASC, ArcadeReplayId DESC index also serves the reverse order.
        if (request.TableOrders is [{ Column: nameof(ReplayList.GameTime), Ascending: true }])
            return query.OrderBy(x => x.CreatedAt).ThenByDescending(x => x.ArcadeReplayId);

        if (request.TableOrders is null || request.TableOrders.Count == 0)
        {
            return query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.ArcadeReplayId);
        }

        IOrderedQueryable<ArcadeReplay>? orderedQuery = null;
        foreach (var order in request.TableOrders)
        {
            switch (order.Column)
            {
                case nameof(ReplayList.GameTime):
                    orderedQuery = orderedQuery == null
                        ? (order.Ascending ? query.OrderBy(x => x.CreatedAt) : query.OrderByDescending(x => x.CreatedAt))
                        : (order.Ascending ? orderedQuery.ThenBy(x => x.CreatedAt) : orderedQuery.ThenByDescending(x => x.CreatedAt));
                    break;
                case nameof(ReplayList.Duration):
                    orderedQuery = orderedQuery == null
                        ? (order.Ascending ? query.OrderBy(x => x.Duration) : query.OrderByDescending(x => x.Duration))
                        : (order.Ascending ? orderedQuery.ThenBy(x => x.Duration) : orderedQuery.ThenByDescending(x => x.Duration));
                    break;
                case nameof(ReplayList.GameMode):
                    orderedQuery = orderedQuery == null
                        ? (order.Ascending ? query.OrderBy(x => x.GameMode) : query.OrderByDescending(x => x.GameMode))
                        : (order.Ascending ? orderedQuery.ThenBy(x => x.GameMode) : orderedQuery.ThenByDescending(x => x.GameMode));
                    break;
            }
        }
        return (orderedQuery ?? query.OrderByDescending(x => x.CreatedAt)).ThenBy(x => x.ArcadeReplayId);
    }
}
