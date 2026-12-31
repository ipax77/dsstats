using dsstats.shared;

namespace dsstats.ratings;

public partial class RatingService
{
    private sealed record Candidates(ReplayMatchDto Upload, List<ReplayMatchDto> Arcade);
    private sealed record Selection(Dictionary<int, ReplayMatchDto> Matches, HashSet<int> Ambiguous);
    private sealed record Pair(ReplayMatchDto Upload, ReplayMatchDto Arcade)
    {
        public ((double End, double Start, double Duration) Timing, double LobbyScore) Rank { get; } =
            (TimingDifferences(Upload, Arcade), Arcade.EndedAt == null ? -GetMatchScore(Upload, Arcade) : 0);
    }

    private static (double End, double Start, double Duration) TimingDifferences(ReplayMatchDto replay, ReplayMatchDto arcade)
    {
        // Replay details record the end of the recording. A leaver's recording
        // can end early, so use the estimated start and duration only to rank.
        var end = arcade.EndedAt;
        var duration = arcade.DurationSeconds;
        double? endDelta = (end - replay.Gametime)?.TotalSeconds;
        double? durationDelta = (double?)duration - replay.Duration;
        return (Math.Abs(endDelta ?? double.PositiveInfinity),
            Math.Abs(endDelta - durationDelta ?? double.PositiveInfinity),
            Math.Abs(durationDelta ?? double.PositiveInfinity));
    }

    private static bool SeedCompatible(ReplayMatchDto replay, ReplayMatchDto arcade) =>
        replay.RandomSeed.HasValue && replay.RandomSeed == arcade.RandomSeed
        && !replay.TE && replay.RegionId == arcade.RegionId
        && replay.GameMode == arcade.GameMode
        && arcade.GameMode is GameMode.Standard or GameMode.Commanders or GameMode.CommandersHeroic or GameMode.BrawlCommanders
        && (arcade.EndedAt is not { } end || (end >= arcade.Gametime && (end - replay.Gametime).Duration() <= ArcadeOffset));

    // A cross-mode link would suppress the Arcade game's contribution to a different rating.
    // The crawled maps do not include Direct Strike TE.
    private static bool BrawlCompatible(ReplayMatchDto upload, ReplayMatchDto arcade) =>
        (upload.GameMode != GameMode.BrawlCommanders && arcade.GameMode != GameMode.BrawlCommanders)
        || (upload.GameMode == arcade.GameMode && !upload.TE && upload.RegionId == arcade.RegionId);

    // The caller has already checked the complete roster and the 12-hour window.
    private static Selection SelectMatches(List<Candidates> group, bool useSeeds)
    {
        Dictionary<int, ReplayMatchDto> matches = [];
        HashSet<int> reserved = [];
        HashSet<int> ambiguous = [];
        if (useSeeds)
        {
            var pairs = group.SelectMany(g => g.Arcade.Where(a => SeedCompatible(g.Upload, a))
                .Select(a => new Pair(g.Upload, a))).ToList();
            // Require a unique best choice in both directions. Resolve stronger
            // pairs first, then reconsider the remaining collisions without them.
            while (pairs.Count > 0)
            {
                var bestUploads = UniqueBest(pairs, p => p.Upload.ReplayId);
                var bestArcade = UniqueBest(pairs, p => p.Arcade.ReplayId);
                bestUploads.IntersectWith(bestArcade);
                if (bestUploads.Count == 0)
                {
                    foreach (var pair in pairs)
                    {
                        ambiguous.Add(pair.Upload.ReplayId);
                        reserved.Add(pair.Arcade.ReplayId);
                    }
                    break;
                }
                foreach (var pair in bestUploads)
                {
                    matches.Add(pair.Upload.ReplayId, pair.Arcade);
                    reserved.Add(pair.Arcade.ReplayId);
                }
                pairs.RemoveAll(p => matches.ContainsKey(p.Upload.ReplayId) || reserved.Contains(p.Arcade.ReplayId));
            }
        }

        foreach (var (upload, candidates) in group)
        {
            if (matches.ContainsKey(upload.ReplayId) || ambiguous.Contains(upload.ReplayId)) continue;
            var scored = candidates.Where(a => !reserved.Contains(a.ReplayId)
                    && BrawlCompatible(upload, a)
                    && (!useSeeds || upload.RandomSeed == null || a.RandomSeed == null))
                .OrderByDescending(a => GetMatchScore(upload, a));
            // Stable ordering retains the historical choice when summary timing is absent.
            var match = (useSeeds ? scored.ThenBy(a => TimingDifferences(upload, a)) : scored).FirstOrDefault();
            if (match == null) continue;
            matches.Add(upload.ReplayId, match);
            reserved.Add(match.ReplayId);
        }
        return new(matches, ambiguous);
    }

    private static HashSet<Pair> UniqueBest(List<Pair> pairs, Func<Pair, int> key)
    {
        HashSet<Pair> result = [];
        foreach (var group in pairs.GroupBy(key))
        {
            var ranked = group.OrderBy(p => p.Rank).Take(2).ToArray();
            if (ranked.Length == 1 || ranked[0].Rank != ranked[1].Rank)
                result.Add(ranked[0]);
        }
        return result;
    }
}
