using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

public static class SqliteSessionReplays
{
    public static async Task<List<SessionReplaySummary>> ReadAsync(DsstatsContext db,
        SessionWindowSettings settings, DateTime utcNow, CancellationToken token)
    {
        var newest = db.Replays.AsNoTracking().OrderByDescending(r => r.Gametime).ThenByDescending(r => r.ReplayId);
        var fromUtc = utcNow.AddHours(-settings.Hours);
        var window = settings.Mode == SessionWindowMode.Time
            ? newest.Where(r => r.Gametime >= fromUtc)
            : newest.Take(settings.ReplayCount);

        // A legacy All rating alone doesn't tell us whether the decoder fetched the full collection.
        var complete = db.Database.SqlQuery<int>($"SELECT ReplayId AS Value FROM DecoderRatingCollections");
        var ratings = ReplayRepository.QueryRatingRows(db.ReplayRatings);
        var rows = await window.AsSplitQuery().Select(r => new
        {
            r.ReplayHash, r.Gametime, r.GameMode, r.Duration, r.WinnerTeam, r.Title,
            Players = r.Players.OrderBy(p => p.GamePos).Select(p => new SessionParticipant(new ToonIdDto
            {
                Region = p.Player!.ToonId.Region, Realm = p.Player.ToonId.Realm, Id = p.Player.ToonId.Id
            }, p.TeamId)).ToList(),
            Ratings = ratings.Where(row => row.ReplayId == r.ReplayId).Select(row => row.Rating).ToList(),
            Complete = complete.Any(id => id == r.ReplayId)
        }).ToListAsync(token);

        return rows.Select(r => new SessionReplaySummary(r.ReplayHash, r.Gametime, r.GameMode,
            r.Duration, r.WinnerTeam, r.Title.EndsWith("TE", StringComparison.Ordinal), r.Players,
            new(r.Ratings, r.Complete && r.Ratings.Count > 0))).ToList();
    }
}
