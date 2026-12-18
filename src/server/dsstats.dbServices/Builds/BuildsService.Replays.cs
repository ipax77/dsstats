using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices.Builds;

public partial class BuildsService
{
    private static async Task<List<ReplayListDto>> GetBuildReplays(
        BuildsRequest request,
        DsstatsContext context,
        CancellationToken token)
    {
        var timeInfo = Data.GetTimePeriodInfo(request.TimePeriod);
        var breakpoint = request.Breakpoint == Breakpoint.None ? Breakpoint.All : request.Breakpoint;
        var matching = MatchingRatings(request, timeInfo, context)
            .Where(rating => rating.ReplayPlayer!.Spawns.Any(s => s.Breakpoint == breakpoint))
            .GroupBy(rating => rating.ReplayRatingId)
            .Select(g => new { RatingId = g.Key, PlayerPos = g.Min(rating => rating.ReplayPlayer!.GamePos) });
        var replays = from rr in context.ReplayRatings.AsNoTracking()
                      join match in matching on rr.ReplayRatingId equals match.RatingId
                      let r = rr.Replay!
                      orderby r.Gametime descending
                      select new ReplayList()
                      {
                          PlayerPos = match.PlayerPos,
                          ReplayHash = r.ReplayHash,
                          GameTime = r.Gametime,
                          GameMode = r.GameMode,
                          Duration = r.Duration,
                          WinnerTeam = r.WinnerTeam,
                          Players = r.Players.Select(s => new ReplayPlayerList()
                          {
                              Name = s.Name,
                              Race = s.Race,
                              OppRace = s.OppRace,
                              Team = s.TeamId,
                              GamePos = s.GamePos,
                          }).ToList(),
                          Exp2Win = rr.ExpectedWinProbability,
                          AvgRating = rr.AvgRating,
                          LeaverType = rr.LeaverType,
                      };

        var list = await replays
            .Take(10)
            .ToListAsync(token);

        return list.Select(replay => replay.GetDto()).ToList();
    }
}
