using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace dsstats.dbServices;

public partial class PlayerService
{
    public async Task<CmdrStrenghtResponse> GetCmdrPlayerInfos(CmdrStrenghtRequest request, CancellationToken token = default)
    {
        try
        {
            var memKey = request.GenMemKey();
            var ratingType = request.RatingType;
            var interest = request.Interest;
            var period = request.TimePeriod;
            return await cache.GetOrCreateAsync(memKey,
                async ct => await LoadCommanderStrength(ratingType, interest, period, ct),
                CachePolicies.CommanderStrength, cancellationToken: token);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error in GetCmdrPlayerInfos");
            throw;
        }
    }

    private async Task<CmdrStrenghtResponse> LoadCommanderStrength(RatingType ratingType, Commander interest,
        TimePeriod period, CancellationToken token)
    {
        var timeInfo = Data.GetTimePeriodInfo(period);

        int limit = 10 * 2;
        if (ratingType == RatingType.CommandersTE || ratingType == RatingType.StandardTE)
        {
            limit = 2 * 2;
        }

        await using var context = await contextFactory.CreateDbContextAsync(token);

        var group = from pr in context.PlayerRatings
                    from rp in pr.Player!.ReplayPlayers
                    join tm in context.ReplayPlayers on new { rp.ReplayId, rp.TeamId } equals new { tm.ReplayId, tm.TeamId }
                    join rr in context.ReplayRatings on tm.ReplayId equals rr.ReplayId
                    join rpr in context.ReplayPlayerRatings
                        on new { rp.ReplayPlayerId, rr.ReplayRatingId } equals new { rpr.ReplayPlayerId, rpr.ReplayRatingId }
                    join trpr in context.ReplayPlayerRatings
                        on new { tm.ReplayPlayerId, rr.ReplayRatingId }
                        equals new { trpr.ReplayPlayerId, trpr.ReplayRatingId }
                    where pr.RatingType == ratingType
                      && rr.RatingType == ratingType
                      && rp.Race == interest
                      && rr.Replay!.Gametime >= timeInfo.Start
                      && (!timeInfo.HasEnd || rr.Replay.Gametime < timeInfo.End)
                      && tm.ReplayPlayerId != rp.ReplayPlayerId
                    group new { pr.Player, rp, rpr, trpr } by new { rp.Player!.ToonId } into g
                    where g.Count() >= limit
                    select new CmdrStrengthItem()
                    {
                        ToonId = new() { Id = g.Key.ToonId.Id, Realm = g.Key.ToonId.Realm, Region = g.Key.ToonId.Region },
                        Count = g.Count() / 2,
                        Wins = g.Count(c => c.rp.Result == PlayerResult.Win) / 2,
                        AvgRating = Math.Round(g.Average(s => s.rpr.RatingBefore)),
                        AvgGain = Math.Round(g.Average(a => a.rpr.RatingDelta), 2),
                        TeamRating = Math.Round(
                            g.Where(x => x.trpr != null)
                             .Average(x => (double?)x.trpr.RatingBefore) ?? 0
                        )
                    };

        var data = await group
            .OrderByDescending(o => o.Count)
            .ToListAsync(token);

        foreach (var item in data)
        {
            item.Name = importService.GetPlayerName(item.ToonId);
        }

        return new() { Items = data };
    }
}
