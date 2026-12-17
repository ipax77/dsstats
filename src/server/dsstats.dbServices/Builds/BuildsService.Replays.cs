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
        bool noOpp = request.Versus == Commander.None;
        var timeInfo = Data.GetTimePeriodInfo(request.TimePeriod);
        var minDuration = request.Breakpoint switch
        {
            Breakpoint.Min5 => 5 * 60,
            Breakpoint.Min10 => 10 * 60,
            Breakpoint.Min15 => 15 * 60,
            _ => 0
        };
        var noDuration = minDuration == 0;
        var matching = MatchingRatings(request, timeInfo, context);
        var replays = from rr in context.ReplayRatings.AsNoTracking()
                      let r = rr.Replay!
                      where (noDuration || r.Duration > minDuration)
                        && matching.Any(rating => rating.ReplayRatingId == rr.ReplayRatingId)
                      orderby r.Gametime descending
                      select new ReplayList()
                      {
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

        return list.Select(replay =>
        {
            var interestPlayer = replay.Players.FirstOrDefault(f =>
                f.Race == request.Interest && (noOpp || f.OppRace == request.Versus));
            replay.PlayerPos = interestPlayer?.GamePos ?? 0;
            return replay.GetDto();
        }).ToList();
    }
}
