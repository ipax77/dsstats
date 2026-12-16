using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;

namespace dsstats.dbServices;

public sealed record StoredReplay(int Id, ReplayEvidence Evidence);

public sealed class ReplayDuplicateAudit
{
    public Dictionary<string, int> Counts { get; } = [];
    public List<string> Examples { get; } = [];

    private void Count(string reason, ReplayEvidence? a = null, ReplayEvidence? b = null)
    {
        int count = Counts[reason] = Counts.GetValueOrDefault(reason) + 1;
        if (count <= 3 && a != null && b != null)
            Examples.Add($"{reason} {a.Hash[..Math.Min(12, a.Hash.Length)]} {b.Hash[..Math.Min(12, b.Hash.Length)]} endDelta={Math.Abs((a.End - b.End).TotalSeconds):F1}s");
    }

    public void Compare(IEnumerable<ReplayEvidence> source, DateTime? from = null, DateTime? until = null)
    {
        // Collapse repeat uploads first so a frequently uploaded game cannot dominate the report.
        List<ReplayEvidence> games = [];
        foreach (var group in source.GroupBy(r => r.Hash))
        {
            var first = group.First();
            var keeper = first;
            foreach (var item in group)
            {
                Count("Entries");
                if (item.Seed.HasValue) Count("SeededEntries");
                if (item.InvalidSeed) Count("InvalidSeeds");
                if (ReferenceEquals(first, item)) continue;
                var kind = ReplayDuplicateMatcher.Compare(keeper, item);
                Count(kind.ToString(), keeper, item);
                if (kind != ReplayMatchKind.Exact) continue;
                keeper = (item.Duration > keeper.Duration ? item : keeper) with { Seed = keeper.Seed ?? item.Seed };
            }
            games.Add(keeper);
            Count("Hashes");
            if (keeper.Seed.HasValue) Count("SeededHashes");
        }

        // Include realm discrepancies for review only. The matcher always checks full ToonIds.
        var matches = new Dictionary<string, int>();
        List<(ReplayEvidence A, ReplayEvidence B)> timingPairs = [];
        foreach (var roster in games.GroupBy(r => string.Join('|', r.Roster.Select(t => $"{t.Region}:{t.Id}"))))
        {
            var ordered = roster.OrderBy(r => r.End).ThenBy(r => r.Hash, StringComparer.Ordinal).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                var a = ordered[i];
                bool inRange = !(a.End < from || a.End >= until);
                for (int j = i - 1; j >= 0; j--)
                {
                    var b = ordered[j];
                    var delta = a.End - b.End;
                    if (delta > ReplayDuplicateMatcher.Window) break;
                    var kind = ReplayDuplicateMatcher.Compare(a, b);
                    bool proposed = kind.IsCandidate();
                    if (proposed)
                    {
                        foreach (var hash in new[] { a.Hash, b.Hash })
                        {
                            matches[hash] = matches.GetValueOrDefault(hash) + 1;
                            if (matches[hash] == 2 && inRange) Count("MultipleCandidates", a, b);
                        }
                    }
                    // Out-of-range competitors affect uniqueness but are reported in their own window.
                    if (!inRange) continue;
                    bool near = delta.TotalSeconds <= 90;
                    bool old = near && a.Candidate.Length > 0 && a.Candidate == b.Candidate;
                    if (near && !a.Roster.SequenceEqual(b.Roster)) Count("RealmReview", a, b);
                    if (a.Seed.HasValue && b.Seed.HasValue && a.Seed != b.Seed && a.Candidate == b.Candidate)
                        Count("DifferentSeeds", a, b);
                    if (kind == ReplayMatchKind.LegacyV2Timing) timingPairs.Add((a, b));
                    else if (kind != ReplayMatchKind.Separate) Count(kind.ToString(), a, b);
                    if (old) Count("LegacyNear");
                    if (old != proposed) Count(old ? "LegacyOnly" : "ProposedOnly", a, b);
                }
            }
        }
        foreach (var (a, b) in timingPairs)
        {
            var kind = matches[a.Hash] == 1 && matches[b.Hash] == 1
                ? ReplayMatchKind.LegacyV2Timing : ReplayMatchKind.Ambiguous;
            Count(kind.ToString(), a, b);
        }
    }

    internal static IQueryable<StoredReplay> Project(IQueryable<Replay> query) =>
        query.AsNoTracking().Select(r => new StoredReplay(r.ReplayId, new ReplayEvidence(
            r.ReplayHash, r.CompatHash, r.RandomSeed, r.Gametime, r.Duration,
            r.RegionId, r.GameMode, r.Title, ReplayEvidence.BuildForMatching(r.Version, r.BaseBuild),
            r.Players.OrderBy(p => p.GamePos).ThenBy(p => p.Player!.ToonId.Id)
                .ThenBy(p => p.Player!.ToonId.Region).ThenBy(p => p.Player!.ToonId.Realm)
                .Select(p => new ToonIdDto
                {
                    Region = p.Player!.ToonId.Region, Realm = p.Player.ToonId.Realm, Id = p.Player.ToonId.Id
                }).ToArray(), r.MiddleChanges, r.WinnerTeam)));

    internal static async Task LoadTimingsAsync(DsstatsContext db, List<StoredReplay> rows,
        IEnumerable<ReplayEvidence> incoming, CancellationToken token)
    {
        if (rows.Count == 0) return;
        var candidates = rows.Select(r => r.Evidence).Concat(incoming).ToLookup(e => e.Candidate);
        var ids = rows.Where(r => candidates[r.Evidence.Candidate].Any(other =>
            ReplayDuplicateMatcher.NeedsTimings(r.Evidence, other))).Select(r => r.Id).ToArray();
        if (ids.Length == 0) return;

        var timings = await db.ReplayPlayers.AsNoTracking().Where(p => ids.Contains(p.ReplayId))
            .OrderBy(p => p.ReplayId).ThenBy(p => p.GamePos).ThenBy(p => p.Player!.ToonId.Id)
            .ThenBy(p => p.Player!.ToonId.Region).ThenBy(p => p.Player!.ToonId.Realm)
            .Select(p => new { p.ReplayId, Timing = new ReplayPlayerTiming(p.GamePos, p.TeamId, p.Race,
                p.Refineries, p.TierUpgrades) }).ToListAsync(token);
        var byId = timings.ToLookup(p => p.ReplayId, p => p.Timing);
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (byId.Contains(row.Id))
                rows[i] = row with { Evidence = row.Evidence with { Timings = byId[row.Id].ToArray() } };
        }
    }

    // Half-open intervals with overlap include games that straddle midnight exactly once.
    public async Task ReadAsync(DsstatsContext db, DateTime from, DateTime until, CancellationToken token)
    {
        for (var start = from; start < until; start = start.AddDays(1))
        {
            var end = start.AddDays(1) < until ? start.AddDays(1) : until;
            // The earlier member of a timing pair may itself have a competing seed match.
            var lower = start - ReplayDuplicateMatcher.Window - TimeSpan.FromSeconds(90);
            var upper = end + ReplayDuplicateMatcher.Window;
            var query = db.Replays.Where(r => r.Gametime >= lower && r.Gametime < upper);
            var rows = await Project(query).ToListAsync(token);
            await LoadTimingsAsync(db, rows, [], token);
            var window = new ReplayDuplicateAudit();
            window.Compare(rows.Select(r => r.Evidence), start, end);
            foreach (var (key, value) in window.Counts)
                if (key is not ("Entries" or "Hashes" or "SeededEntries" or "SeededHashes" or "InvalidSeeds"))
                    Counts[key] = Counts.GetValueOrDefault(key) + value;
            Examples.AddRange(window.Examples.Take(Math.Max(0, 30 - Examples.Count)));
            foreach (var row in rows.Where(r => r.Evidence.End >= start && r.Evidence.End < end))
            {
                Count("Entries");
                if (row.Evidence.Seed.HasValue) Count("SeededEntries");
                if (row.Evidence.InvalidSeed) Count("InvalidSeeds");
            }
            var linked = await (from replay in query
                                join link in db.ReplayArcadeMatches on replay.ReplayId equals link.ReplayId
                                join summary in db.ArcadeReplaySummaries on link.ArcadeReplayId equals summary.ArcadeReplayId
                                where replay.Gametime >= start && replay.Gametime < end
                                    && replay.RandomSeed != null && summary.RandomSeed != null
                                select replay.RandomSeed == summary.RandomSeed).ToListAsync(token);
            foreach (bool agree in linked) Count(agree ? "ArcadeAgreement" : "ArcadeMismatch");
        }
    }
}
