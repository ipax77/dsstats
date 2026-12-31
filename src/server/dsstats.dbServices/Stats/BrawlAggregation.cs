using dsstats.shared;

namespace dsstats.dbServices.Stats;

internal static partial class BrawlAggregation
{
    private sealed record Observation(BrawlGame Game, BrawlAppearance[] Players);

    public static BrawlStatsResponse Calculate(List<BrawlGame> games, DateTime asOf, StatsRequest request,
        ResolvedStatsFilter f, CancellationToken token, BrawlCurrent? current = null, DateTime? recentAsOf = null)
    {
        var options = request.Brawl!;
        var coverage = new BrawlCoverage();
        var known = new List<Observation>();
        if (current?.Selected is string key)
            options = options with { Exact = true, Modifiers = key.Split(',') };
        var auras = options.View is BrawlStatsView.Auras or BrawlStatsView.AuraExamples
            or BrawlStatsView.Builds or BrawlStatsView.BuildExamples;
        var isDetail = options.View is BrawlStatsView.Examples or BrawlStatsView.AuraExamples or BrawlStatsView.BuildExamples;
        var selection = new Selection(options.Modifiers, options.Exact);
        var buildKey = BrawlStatsOptions.BuildKey(options.Build);
        // Establish run boundaries before rating, date or commander filters. Never search backwards
        // for an older run just because this one has no published ratings yet.
        var latest = current != null || options.LatestRun ? Latest(games, selection.Key, options) : null;
        foreach (var g in games)
        {
            token.ThrowIfCancellationRequested();
            if (options.LatestRun && (latest == null || g.Time < latest.First || g.Time > latest.Last)) continue;
            var rating = g.Rating;
            if (g.Time < f.FromDate || g.Time >= f.ToDate || options.RegionId != 0 && g.Region != options.RegionId ||
                g.Duration < f.DurationFrom || g.Duration > f.DurationTo ||
                !InRange(rating?.AvgRating, f.TeamRatingFrom, f.TeamRatingTo) ||
                !InRange(rating?.ExpectedWinProbability, f.Exp2WinFrom, f.Exp2WinTo)) continue;

            coverage.Total++;
            if (g.Combo == null || (!options.IncludeScheduled || auras) && g.Source == BrawlModifierSource.Scheduled) continue;
            if (auras && (g.Combo.Slots == 0 || isDetail && g.Combo.Slots != options.AuraSlots)) continue;
            if (isDetail && !selection.Matches(g.Combo)) continue;
            if (g.Source == BrawlModifierSource.Decoded) coverage.Decoded++;
            else coverage.Scheduled++;

            var eligible = true;
            if (rating == null) { coverage.Unrated++; eligible = false; }
            else
            {
                if (rating.IsPreRating) { coverage.Preliminary++; eligible = false; }
                if (rating.LeaverType != LeaverType.None)
                {
                    coverage.Leavers++;
                    if (!request.WithLeavers) eligible = false;
                }
                if (g.Players.Length != 6 || g.Players.Select(p => p.Player).Distinct().Count() != 6 ||
                    g.Players.Any(p => p.RatingId != rating.ReplayRatingId || p.Gain == null || p.Rating == null))
                {
                    coverage.InvalidRosters++;
                    eligible = false;
                }
            }

            BrawlAppearance[] players = [];
            if (eligible)
            {
                coverage.ExcludedCommanders += g.Players.Count(p => !BrawlStatsOptions.IsCommander(p.Commander));
                players = g.Players.Where(p => BrawlStatsOptions.IsCommander(p.Commander)
                    && InRange(p.Rating, f.RatingFrom, f.RatingTo) && (!isDetail || p.Commander == request.Interest)
                    && (options.View != BrawlStatsView.AuraExamples ||
                        Complete(p.Picks, g.Combo.Slots, null) && p.Picks!.Any(a => a.Aura == options.Aura))
                    && (options.View != BrawlStatsView.BuildExamples ||
                        Complete(p.Picks, g.Combo.Slots, null) && BuildKey(p) == buildKey)).ToArray();
                if (players.Length > 0) coverage.Eligible++;
            }
            if (!isDetail || players.Length > 0) known.Add(new(g, players));
        }

        if (isDetail)
        {
            return new()
            {
                AsOfUtc = asOf, RecentAsOfUtc = recentAsOf, ExampleCount = known.Count,
                Examples = known.AsEnumerable().Reverse().Skip(options.Page * BrawlStatsOptions.PageSize)
                    .Take(BrawlStatsOptions.PageSize)
                    .Select(x => new BrawlExample(x.Game.Hash, x.Game.Time, x.Game.Region, x.Game.Combo!.Key,
                        x.Game.Source, x.Players.Length, x.Players.Count(p => p.Win), x.Players.Average(p => p.Gain!.Value)))
                    .ToList()
            };
        }

        var eligibleGames = known.Where(x => x.Players.Length != 0).ToArray();
        if (options.View == BrawlStatsView.Builds)
            return new()
            {
                AsOfUtc = asOf, RecentAsOfUtc = recentAsOf, Coverage = coverage, Latest = latest,
                Builds = BuildReport(eligibleGames, request.Interest, options, selection, token)
            };
        if (auras) return AuraMatrix(eligibleGames, asOf, coverage, options, selection, token);
        var baselines = new Dictionary<Commander, Sample>();
        foreach (var row in eligibleGames)
        {
            foreach (var player in row.Players)
            {
                if (!baselines.TryGetValue(player.Commander, out var sample))
                    baselines[player.Commander] = sample = new();
                sample.Add(row.Game, player);
            }
        }
        var summaries = baselines.ToDictionary(x => x.Key, x => x.Value.Summarize());
        if (current != null)
        {
            var matches = known.Where(x => selection.Matches(x.Game.Combo!)).ToList();
            var slots = options.Modifiers.Count(n => n == "Aura");
            var exact = matches.Where(x => x.Game.Source == BrawlModifierSource.Decoded)
                .Select(x => new Observation(x.Game, x.Players.Where(p => p.Commander == request.Interest).ToArray()))
                .Where(x => x.Players.Length > 0).ToArray();
            var choices = slots > 0 && request.Interest != Commander.None;
            var pickOptions = options with { AuraSlots = slots, RankBuilds = true };
            return new()
            {
                AsOfUtc = asOf, RecentAsOfUtc = recentAsOf, Latest = latest, Coverage = coverage,
                Current = current with
                {
                    LastRated = matches.LastOrDefault(x => x.Game.Rating is { IsPreRating: false })?.Game.Time,
                    ModifierNames = current.ModifierNames.Concat(games.Where(g => g.Combo != null)
                        .SelectMany(g => g.Combo!.Names)).Distinct().Order(StringComparer.Ordinal).ToArray()
                },
                History = History(matches), Baselines = summaries,
                Columns = [Column(selection, eligibleGames, summaries, token)],
                Auras = choices ? AuraMatrix(exact, asOf, coverage, pickOptions, selection, token).Auras : null,
                Builds = choices ? BuildReport(exact, request.Interest, pickOptions, selection, token) : null
            };
        }
        var result = new BrawlStatsResponse
        {
            AsOfUtc = asOf, Coverage = coverage, History = History(known),
            Baselines = summaries
        };
        var names = known.SelectMany(x => x.Game.Combo!.Names).Distinct().Order(StringComparer.Ordinal).ToList();
        if (options.Modifiers.Length != 0 && (options.Exact || options.Modifiers.Length > 1 || !names.Contains(selection.Key)))
            result.Columns.Add(Column(selection, eligibleGames, result.Baselines, token));
        foreach (var name in names)
            result.Columns.Add(Column(new Selection([name], false), eligibleGames, result.Baselines, token));
        return result;
    }

    private static bool InRange(double? value, double? min, double? max) =>
        (min == null || value >= min) && (max == null || value <= max);

    private static BrawlPeriod? Latest(List<BrawlGame> games, string key, BrawlStatsOptions options)
    {
        BrawlPeriod? period = null;
        foreach (var g in games.AsEnumerable().Reverse())
        {
            if (g.Combo?.Key != key || options.RegionId != 0 && g.Region != options.RegionId ||
                !options.IncludeScheduled && g.Source == BrawlModifierSource.Scheduled) continue;
            if (period != null && period.First - g.Time > TimeSpan.FromDays(7)) break;
            period = new(g.Time, period?.Last ?? g.Time);
        }
        return period;
    }

    // Keep recurring combinations in separate runs. Concurrent variants (e.g. Superscan) can overlap.
    private static List<BrawlRun> History(List<Observation> rows)
    {
        var history = new List<BrawlRun>();
        foreach (var group in rows.GroupBy(x => x.Game.Combo!.Key))
        {
            var run = new List<Observation>();
            foreach (var row in group)
            {
                if (run.Count > 0 && row.Game.Time - run[^1].Game.Time > TimeSpan.FromDays(7))
                {
                    history.Add(Summarize(run));
                    run.Clear();
                }
                run.Add(row);
            }
            history.Add(Summarize(run));
        }
        return history.OrderByDescending(x => x.Last).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();

        static BrawlRun Summarize(List<Observation> run) => new(run[0].Game.Combo!.Key,
            run[0].Game.Time, run[^1].Game.Time, run.Count,
            run.Count(x => x.Game.Rating is { IsPreRating: false }), run.Count(x => x.Players.Length > 0),
            run.SelectMany(x => x.Game.Players).Select(p => p.Player).Distinct().Count(),
            run[0].Game.Combo!.Slots, run.Count(x => x.Game.Source == BrawlModifierSource.Scheduled));
    }

    private sealed class Selection(string[] names, bool exact)
    {
        public string Key { get; } = BrawlStatsOptions.Key(names);
        public bool Exact => exact;
        public Dictionary<string, int> Required { get; } = names.CountBy(x => x).ToDictionary();

        public bool Matches(BrawlCombination combo)
        {
            if (exact) return combo.Key == Key;
            foreach (var (name, count) in Required)
                if (combo.Counts.GetValueOrDefault(name) < count) return false;
            return true;
        }

        // For a stack threshold, lower nonzero counts are neither the target nor an absence.
        public bool IsReference(BrawlCombination combo) =>
            exact || Required.Count != 1 || !combo.Counts.ContainsKey(names[0]);
    }

    private static BrawlColumn Column(Selection selection, Observation[] rows,
        Dictionary<Commander, BrawlSample> baselines, CancellationToken token)
    {
        var groups = baselines.Keys.ToDictionary(c => c, _ => (Target: new Sample(), Reference: new Sample()));
        int games = 0;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var combo = row.Game.Combo!;
            bool match = selection.Matches(combo);
            if (match) games++;
            else if (!selection.IsReference(combo)) continue;
            foreach (var player in row.Players)
            {
                var group = groups[player.Commander];
                if (match) group.Target.Add(row.Game, player, selection);
                else group.Reference.Add(row.Game, player);
            }
        }
        var cells = new Dictionary<Commander, BrawlCell>();
        foreach (var (commander, (target, reference)) in groups)
        {
            var companions = target.Companions.OrderByDescending(x => x.Value)
                .ThenBy(x => x.Key, StringComparer.Ordinal).Take(5).ToDictionary();
            cells[commander] = Score(target.Summarize(), reference.Summarize(),
                baselines[commander].AvgGain!.Value, target.Keys.Count, companions);
        }
        return new(selection.Key, selection.Exact, games, cells);
    }

    private sealed class Sample
    {
        private int lastId = -1, appearances, wins, replays;
        private double rating, gain;
        private readonly Dictionary<int, int> players = [];
        public HashSet<string> Keys { get; } = [];
        public Dictionary<string, int> Companions { get; } = [];

        public void Add(BrawlGame game, BrawlAppearance player, Selection? target = null)
        {
            appearances++;
            if (player.Win) wins++;
            gain += player.Gain!.Value;
            rating += player.Rating!.Value;
            players[player.Player] = players.GetValueOrDefault(player.Player) + 1;
            // Each game's appearances arrive together, including mirror matches.
            if (lastId == game.Id) return;
            replays++;
            lastId = game.Id;
            if (target == null) return;
            Keys.Add(game.Combo!.Key);
            foreach (var name in game.Combo.Names)
                if (!target.Required.ContainsKey(name))
                    Companions[name] = Companions.GetValueOrDefault(name) + 1;
        }

        public BrawlSample Summarize() => new(appearances, wins, replays, players.Count,
            players.Count == 0 ? 0 : players.Values.Max(),
            appearances == 0 ? null : rating / appearances, appearances == 0 ? null : gain / appearances);
    }

    internal static BrawlCell Score(BrawlSample target, BrawlSample reference, double baseline,
        int combinations, Dictionary<string, int> companions)
    {
        var strength = BrawlSample.GetSupport(target.Replays, target.Players);
        var delta = target.AvgGain - reference.AvgGain;
        var (difference, adjusted) = AdjustDifference(target, reference, delta);
        return new(target, reference, delta,
            strength >= BrawlSupport.VerySparse ? baseline + Weight(target.Replays) * (target.AvgGain - baseline) : null,
            adjusted, strength, difference, combinations, companions);
    }

    private static double Weight(int n) => n / (n + 100d);

    private static (BrawlSupport Support, double? Adjusted) AdjustDifference(BrawlSample target,
        BrawlSample reference, double? delta)
    {
        int n = Math.Min(target.Replays, reference.Replays);
        var support = target.Replays == 0 ? BrawlSupport.NoData :
            reference.Replays == 0 ? BrawlSupport.NoAlternative :
            BrawlSample.GetSupport(n, Math.Min(target.Players, reference.Players));
        return (support, support >= BrawlSupport.VerySparse ? Weight(n) * delta : null);
    }
}
