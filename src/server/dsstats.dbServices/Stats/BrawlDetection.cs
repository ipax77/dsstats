using dsstats.shared;

namespace dsstats.dbServices.Stats;

internal static class BrawlDetection
{
    internal static List<BrawlRegion> Regions(IEnumerable<BrawlGame> games, DateTime now)
    {
        var byRegion = games.Where(g => g.Time <= now && g.Time >= now.AddDays(-14))
            .DistinctBy(g => g.Id).ToLookup(g => g.Region);
        return Enumerable.Range(1, 4).Select(id =>
        {
            var window = byRegion[id].Where(g => g.Time >= now.AddDays(-1)).ToArray();
            var decoded = byRegion[id].Where(g => g.Source == BrawlModifierSource.Decoded)
                .OrderByDescending(g => g.Time).ToArray();
            var choices = Choices(decoded.Where(g => g.Time >= now.AddDays(-1)));
            var prior = Choices(decoded.Where(g => g.Time < now.AddDays(-1)))
                .Where(c => choices.All(x => x.Key != c.Key)).OrderByDescending(c => c.Last).Take(5).ToList();
            var known = choices.Sum(x => x.Games);
            var last = decoded.FirstOrDefault()?.Time;
            // A fresh conflicting game can signal a reset before the old majority drops below 80%.
            var status = last == null ? BrawlDetectionStatus.NoData
                : last < now.AddHours(-12) ? BrawlDetectionStatus.Stale
                : known < 10 ? BrawlDetectionStatus.Sparse
                : choices[0].Games * 5 < known * 4 || choices[0].Last != last || choices.Skip(1).Any(c => c.Last == last)
                    ? BrawlDetectionStatus.Split : BrawlDetectionStatus.Confirmed;
            return new BrawlRegion(id, window.Length, known, last, status, choices, prior);
        }).ToList();
    }

    private static List<BrawlRecentChoice> Choices(IEnumerable<BrawlGame> games) =>
        games.GroupBy(g => g.Combo!.Key).Select(g => new BrawlRecentChoice(g.Key, g.Count(),
            g.Count(x => x.Rating is { IsPreRating: false }), g.Max(x => x.Time)))
            .OrderByDescending(x => x.Games).ThenByDescending(x => x.Last).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();

    internal static BrawlCurrent Select(List<BrawlRegion> regions, DateTime now, BrawlStatsOptions options)
    {
        // Require independent NA and EU confirmation globally. Include any other reporting regions.
        var required = regions.Where(r => options.RegionId == 0 ? r.RegionId <= 2 || r.Known > 0
            : r.RegionId == options.RegionId).ToArray();
        string? detected = required.Length > 0 && required.All(r => r.Status == BrawlDetectionStatus.Confirmed)
            && required.Select(r => r.Choices[0].Key).Distinct().Count() == 1 ? required[0].Choices[0].Key : null;
        var selected = options.Exact ? BrawlStatsOptions.Key(options.Modifiers) : detected;
        var names = regions.SelectMany(r => r.Choices.Concat(r.Earlier)).SelectMany(c => c.Key.Split(','))
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        return new(now.AddDays(-1), now, regions, detected, selected, null, names);
    }
}
