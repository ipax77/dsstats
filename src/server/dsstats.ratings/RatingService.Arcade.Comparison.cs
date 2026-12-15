using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.ratings;

public sealed record ArcadeMatchComparison(
    int RegionId, int ReplayId, int? ExistingId, int? LegacyId, int? ProposedId,
    bool SeedConfirmed, bool Ambiguous, double? EndOffsetSeconds, double? StartOffsetSeconds, int? DurationDifferenceSeconds,
    bool? CrossesRatingCutoff);

public partial class RatingService
{
    // Simulate both policies on the same bounded sample. Include already linked games
    // for comparison, reserving links to uploads outside the sample or excluded from it.
    public static async Task<List<ArcadeMatchComparison>> CompareArcadeMatchesAsync(
        DsstatsContext db, DateTime from, DateTime until, CancellationToken token = default)
    {
        if (from >= until || until - from > TimeSpan.FromDays(7))
            throw new ArgumentOutOfRangeException(nameof(until), "Select a positive interval of at most seven days.");
        var sample = db.Replays.AsNoTracking().Where(r => r.Gametime >= from && r.Gametime < until)
            .Where(r => !db.ReplayArcadeMatchExclusions.Any(e => e.ReplayId == r.ReplayId));
        var uploads = await ProjectUploads(sample.OrderBy(r => r.Gametime).ThenBy(r => r.ReplayId)).ToListAsync(token);
        var links = await db.ReplayArcadeMatches.Where(m => sample.Any(r => r.ReplayId == m.ReplayId))
            .ToDictionaryAsync(m => m.ReplayId, m => (int?)m.ArcadeReplayId, token);
        var start = WindowStart(from);
        var end = WindowEnd(until);
        var arcade = await ProjectArcade(db.ArcadeReplays.AsNoTracking()
            .Where(a => a.CreatedAt >= start && a.CreatedAt <= end)
            .Where(a => !db.ReplayArcadeMatches.Any(m => m.ArcadeReplayId == a.ArcadeReplayId &&
                !sample.Any(r => r.ReplayId == m.ReplayId)))).ToListAsync(token);
        var cache = arcade.GroupBy(GetOrderedToonKey).ToDictionary(g => g.Key, g => g.ToList());

        List<ArcadeMatchComparison> rows = [];
        foreach (var roster in uploads.GroupBy(GetOrderedToonKey))
        {
            token.ThrowIfCancellationRequested();
            var group = roster.Select(r => new Candidates(r, GetCandidates(cache, roster.Key, r.Gametime).ToList())).ToList();
            var legacy = SelectMatches(group, false);
            var proposed = SelectMatches(group, true);
            foreach (var replay in roster)
            {
                var old = legacy.Matches.GetValueOrDefault(replay.ReplayId);
                var match = proposed.Matches.GetValueOrDefault(replay.ReplayId);
                var offset = (match?.EndedAt - replay.Gametime)?.TotalSeconds;
                var delta = match?.DurationSeconds - replay.Duration;
                rows.Add(new(replay.RegionId, replay.ReplayId, links.GetValueOrDefault(replay.ReplayId),
                    old?.ReplayId, match?.ReplayId, match != null && SeedCompatible(replay, match),
                    proposed.Ambiguous.Contains(replay.ReplayId), offset, offset - delta, delta,
                    match?.DurationSeconds is { } seconds ? (seconds > 300) != (match.Duration > 300) : null));
            }
        }
        return rows;
    }
}
