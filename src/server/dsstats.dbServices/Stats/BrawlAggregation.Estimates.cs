using dsstats.shared;

namespace dsstats.dbServices.Stats;

internal static partial class BrawlAggregation
{
    private static BrawlSample Summarize(IEnumerable<Build> builds)
    {
        var sample = new Sample();
        foreach (var b in builds) sample.Add(b.Game, b.Player);
        return sample.Summarize();
    }

    private static BrawlTiming Timing(Build[] builds)
    {
        var timed = builds.Where(b => b.Player.Picks![0].GameLoop > 0 &&
            b.Player.Picks[^1].GameLoop >= b.Player.Picks[0].GameLoop).ToArray();
        const double cutoff = BrawlTiming.EarlySeconds * 22.4;
        return new(timed.Average(b => b.Player.Picks![0].GameLoop / (double?)22.4),
            timed.Average(b => b.Player.Picks![^1].GameLoop / (double?)22.4),
            Summarize(timed.Where(b => b.Player.Picks![^1].GameLoop <= cutoff)),
            Summarize(timed.Where(b => b.Player.Picks![^1].GameLoop > cutoff)));
    }

    private static double? EqualPlayers(IEnumerable<Build> rows) =>
        rows.GroupBy(b => b.Player.Player).Average(g => g.Average(b => b.Player.Gain));

    // Each replay belongs to a single modifier context. A mirror can contribute to both sides.
    private struct Pair
    {
        public int Count, OtherCount;
        public double Sum, OtherSum;

        public void Add(Pair p)
        {
            Count += p.Count;
            Sum += p.Sum;
            OtherCount += p.OtherCount;
            OtherSum += p.OtherSum;
        }
    }

    private static double? Difference(Pair[] pairs)
    {
        int weight = 0;
        double delta = 0;
        foreach (var pair in pairs)
        {
            int w = Math.Min(pair.Count, pair.OtherCount);
            if (w == 0) continue;
            weight += w;
            delta += w * (pair.Sum / pair.Count - pair.OtherSum / pair.OtherCount);
        }
        return weight == 0 ? null : delta / weight;
    }

    private const int Resamples = 1000;
    private static BrawlInterval? Interval(List<double> values)
    {
        if (values.Count < Resamples * 0.8) return null;
        values.Sort();
        return new(values[(int)(values.Count * .025)], values[(int)Math.Ceiling(values.Count * .975) - 1]);
    }

    private static BrawlEstimate Estimate(Build[] target, Build[] other, CancellationToken token)
    {
        var sample = Summarize(target);
        var shared = target.Select(b => b.Game.Combo!.Key).Intersect(other.Select(b => b.Game.Combo!.Key)).ToHashSet();
        var matched = Summarize(target.Where(b => shared.Contains(b.Game.Combo!.Key)));
        var reference = Summarize(other.Where(b => shared.Contains(b.Game.Combo!.Key)));
        var top = target.CountBy(b => b.Player.Player).OrderByDescending(x => x.Value).ThenBy(x => x.Key).FirstOrDefault().Key;
        var equal = EqualPlayers(target);
        var without = target.Where(b => b.Player.Player != top).Average(b => b.Player.Gain);

        var contexts = new Dictionary<string, int>();
        var games = new Dictionary<int, (int Context, Pair Contributions)>();
        void Add(Build b, bool isTarget)
        {
            var key = b.Game.Combo!.Key;
            contexts.TryAdd(key, contexts.Count);
            var pair = games.GetValueOrDefault(b.Game.Id).Contributions;
            if (isTarget) { pair.Count++; pair.Sum += b.Player.Gain!.Value; }
            else { pair.OtherCount++; pair.OtherSum += b.Player.Gain!.Value; }
            games[b.Game.Id] = (contexts[key], pair);
        }
        foreach (var b in target) Add(b, true);
        foreach (var b in other) Add(b, false);
        var clusters = games.Values.ToArray();
        var pairs = new Pair[contexts.Count];
        foreach (var (index, pair) in clusters) pairs[index].Add(pair);
        var delta = Difference(pairs);

        double? Sensitivity(bool removeTop)
        {
            var adjusted = new Pair[contexts.Count];
            void Fill(Build[] rows, bool left)
            {
                foreach (var g in rows.Where(b => !removeTop || b.Player.Player != top).GroupBy(b => b.Game.Combo!.Key))
                {
                    var n = g.Count();
                    double sum = removeTop ? g.Sum(b => b.Player.Gain!.Value) : EqualPlayers(g)!.Value * n;
                    ref var pair = ref adjusted[contexts[g.Key]];
                    if (left) { pair.Count = n; pair.Sum = sum; }
                    else { pair.OtherCount = n; pair.OtherSum = sum; }
                }
            }
            Fill(target, true);
            Fill(other, false);
            return Difference(adjusted);
        }

        var equalDelta = Sensitivity(false);
        var withoutDelta = Sensitivity(true);
        var gains = new List<double>(Resamples);
        var differences = new List<double>(Resamples);
        bool compare = matched.Replays >= 2 && reference.Replays >= 2;
        if (sample.Replays >= 2)
        {
            // Resample whole games, then recompute overlap, both means and the smaller-side weights.
            var random = new Random(1729);
            for (int i = 0; i < Resamples; i++)
            {
                token.ThrowIfCancellationRequested();
                Array.Clear(pairs);
                int count = 0;
                double sum = 0;
                for (int j = 0; j < clusters.Length; j++)
                {
                    var (index, pair) = clusters[random.Next(clusters.Length)];
                    pairs[index].Add(pair);
                    count += pair.Count;
                    sum += pair.Sum;
                }
                if (count > 0) gains.Add(sum / count);
                if (compare && Difference(pairs) is double value) differences.Add(value);
            }
        }

        static bool Flips(double? original, double? alternative) => original.HasValue &&
            (!alternative.HasValue || Math.Sign(original.Value) != Math.Sign(alternative.Value));
        bool unstable = Flips(sample.AvgGain, equal) || Flips(sample.AvgGain, without) ||
            Flips(delta, equalDelta) || Flips(delta, withoutDelta);
        return new(sample, Interval(gains), equal, without, Timing(target), matched, reference, shared.Count,
            delta, Interval(differences), equalDelta, withoutDelta, unstable);
    }
}
