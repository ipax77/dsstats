using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace dsstats.dbServices;

public sealed record ReplayMatchingOptions(bool MergeSeeded = false, bool MergeFallback = false,
    bool MergeHeaders = false, ReplayTimingPolicy? Timing = null, bool MetadataSync = false);
public sealed record ReplayImportReport(Dictionary<string, string> CanonicalHashes, int Conflicts);

public partial class ImportService
{
    private ReplayTimingPolicy Timing => matching?.Timing ?? new();

    private sealed record Recording(ReplayImportDto Import, ReplayEvidence Evidence);

    private sealed class Game(ReplayEvidence evidence, int id = 0)
    {
        public int Id { get; } = id;
        public string Hash { get; } = evidence.Hash;
        public ReplayEvidence Evidence { get; private set; } = evidence;
        public HashSet<string> KnownAliases { get; } = [];
        public List<Recording> Inputs { get; } = [];
        public Recording? Upgrade { get; private set; }

        public List<DateTime> PriorStarts { get; } = [];

        public bool Fits(ReplayEvidence candidate, int seconds) =>
            candidate.Source != GameStartTimeSource.ReplayHeader || PriorStarts.All(s =>
                Math.Abs((candidate.Start!.Value - s).TotalSeconds) <= seconds);

        public void Add(Recording recording)
        {
            Inputs.Add(recording);
            var seed = Evidence.Seed ?? recording.Evidence.Seed;
            var prior = Evidence;
            var next = recording.Evidence;
            if (next.Source == GameStartTimeSource.ReplayHeader) PriorStarts.Add(next.Start!.Value);
            if ((Id == 0 && Upgrade == null) || (next.Duration >= prior.Duration
                && (next.WinnerTeam != 0 || prior.WinnerTeam == 0)
                && (next.Duration > prior.Duration || (prior.WinnerTeam == 0 && next.WinnerTeam != 0))))
            {
                Upgrade = recording;
                Evidence = recording.Evidence with { Hash = Hash };
            }
            var timing = next.Source > prior.Source ? next : prior;
            Evidence = Evidence with { Seed = seed, GameStartTime = timing.GameStartTime,
                Source = timing.Source, StartHash = timing.StartHash };
        }
    }

    // A replay hash already commits to the ordered roster. Check the remaining
    // metadata and all enrichment paths before skipping a retry of an entire batch.
    private async Task<ReplayImportReport?> TryUnchangedBatch(DsstatsContext db,
        List<Recording> inputs, CancellationToken token)
    {
        var hashes = inputs.Select(x => x.Evidence.Hash).Distinct().ToArray();
        var rows = await db.Replays.AsNoTracking().AsSplitQuery().Where(r => hashes.Contains(r.ReplayHash))
            .Select(r => new
            {
                r.ReplayHash, r.RandomSeed, r.RegionId, r.GameMode, r.TE, r.Duration, r.WinnerTeam,
                r.GameStartTimeSource, r.Gametime,
                Shares = db.ReplayShares.Where(s => s.ReplayId == r.ReplayId && s.Version == 1).Select(s => s.Digest).ToArray(),
                Recordings = db.ReplayRecordings.Where(s => s.ReplayId == r.ReplayId).ToArray(),
                Slots = r.Players.OrderBy(p => p.GamePos).ThenBy(p => p.Player!.ToonId.Id)
                    .ThenBy(p => p.Player!.ToonId.Region).ThenBy(p => p.Player!.ToonId.Realm)
                    .Select(p => new ReplaySlot(p.GamePos, p.TeamId)).ToArray(),
                // Legacy sidecars have no source row and may predate a gameplay upgrade.
                Playback = r.SpawnPlayback != null && db.ReplayRecordings.Any(x =>
                    x.ReplayId == r.ReplayId && x.PlaybackSource && x.Duration == r.Duration),
                Uploaders = r.Players.Where(p => p.IsUploader).Select(p => p.PlayerId).ToArray()
            }).ToDictionaryAsync(r => r.ReplayHash, token);
        if (rows.Count != hashes.Length) return null;
        // A retry can recover a missing selection even when the evidence is already stored.
        if (rows.Values.Any(r => FindLegacyRecording(r.ReplayHash, r.Gametime, r.Duration, r.Recordings) != null))
            return null;
        foreach (var input in inputs)
        {
            var e = input.Evidence;
            var row = rows[e.Hash];
            if (e.InvalidSeed || row.RandomSeed is < 0 or > uint.MaxValue
                || (e.Seed.HasValue && e.Seed != row.RandomSeed)
                || e.Region != row.RegionId || e.Mode != row.GameMode
                || e.Title.EndsWith("TE", StringComparison.OrdinalIgnoreCase) != row.TE
                || !row.Slots.SequenceEqual(e.Slots!)
                || (row.WinnerTeam == 0 && e.WinnerTeam != 0)
                || e.Source > row.GameStartTimeSource
                || ((e with { Seed = row.RandomSeed }).Digest is { } digest && !row.Shares.Contains(digest))
                || !row.Recordings.Any(r => r.Hash == e.Hash && r.EndTicks == e.End.Ticks
                    && (!e.RecordingDurationMs.HasValue || r.RecordingDurationMs == e.RecordingDurationMs))
                || e.Duration > row.Duration || (input.Import.SpawnPlayback != null && !row.Playback))
                return null;
            foreach (var p in input.Import.Replay.Players.Where(p => p.IsUploader))
                if (!toonIdPlayerIdDict.TryGetValue(ToKey(p.Player.ToonId), out var player)
                    || !row.Uploaders.Contains(player.PlayerId)) return null;
        }
        return new(hashes.ToDictionary(h => h), 0);
    }

    private static async Task<List<StoredReplay>> FindCandidates(
        DsstatsContext db, List<Recording> inputs, int[] aliasIds, CancellationToken token)
    {
        var hashes = inputs.Select(x => x.Evidence.Hash).Distinct().ToArray();
        var candidates = inputs.Select(x => x.Evidence.Candidate).Distinct().ToArray();
        var regions = inputs.Select(x => x.Evidence.Region).Distinct().ToArray();
        var seeds = inputs.Select(x => x.Evidence.Seed).OfType<long>().Distinct().ToArray();
        var first = inputs.Min(x => x.Evidence.End);
        var last = inputs.Max(x => x.Evidence.End);
        var lower = first < DateTime.MinValue.AddHours(12) ? DateTime.MinValue : first.AddHours(-12);
        var upper = last > DateTime.MaxValue.AddHours(-12) ? DateTime.MaxValue : last.AddHours(12);

        // Separate index probes. In particular, never scan all rows with a null seed.
        var range = db.Replays.Where(r => r.Gametime >= lower && r.Gametime <= upper);
        var ids = db.Replays.Where(r => hashes.Contains(r.ReplayHash)).Select(r => r.ReplayId)
            .Union(range.Where(r => candidates.Contains(r.CompatHash)).Select(r => r.ReplayId));
        if (seeds.Length > 0)
            ids = ids.Union(range.Where(r => regions.Contains(r.RegionId) && r.RandomSeed.HasValue
                && seeds.Contains(r.RandomSeed.Value)).Select(r => r.ReplayId));
        var matched = await ids.ToListAsync(token);
        var all = matched.Concat(aliasIds).Distinct().ToArray();
        return all.Length == 0 ? [] : await ReplayDuplicateAudit.Project(
            db.Replays.Where(r => all.Contains(r.ReplayId))).ToListAsync(token);
    }

    private async Task<(List<Game> Games, int Conflicts)> MatchBatch(DsstatsContext db,
        List<Recording> inputs, string source, CancellationToken token)
    {
        var hashes = inputs.Select(r => r.Evidence.Hash).Distinct().ToArray();
        var aliases = await db.ReplayHashAliases.Where(a => hashes.Contains(a.Hash))
            .ToDictionaryAsync(a => a.Hash, a => a.ReplayId, token);
        var stored = await FindCandidates(db, inputs, aliases.Values.ToArray(), token);
        await ReplayDuplicateAudit.LoadTimingsAsync(db, stored, inputs.Select(x => x.Evidence), token);
        var existing = stored.ToDictionary(r => r.Id, r => new Game(r.Evidence, r.Id));
        if (matching!.MergeHeaders && existing.Count > 0)
        {
            var ids = existing.Keys.ToArray();
            var history = await db.ReplayRecordings.AsNoTracking().Where(r => ids.Contains(r.ReplayId)
                && r.RecordingDurationMs != null).ToListAsync(token);
            foreach (var row in history)
                if (ReplayTiming.HeaderStart(new(row.EndTicks, DateTimeKind.Utc), row.Duration, row.RecordingDurationMs) is { } time)
                    existing[row.ReplayId].PriorStarts.Add(time);
        }
        var byHash = existing.Values.ToDictionary(g => g.Hash);
        foreach (var (alias, id) in aliases)
        {
            byHash.Add(alias, existing[id]);
            existing[id].KnownAliases.Add(alias);
        }

        List<ReplayImportConflict> conflicts = [];
        foreach (var input in inputs)
        {
            var e = input.Evidence;
            byHash.TryGetValue(e.Hash, out var game);
            var reason = game == null
                ? (e.InvalidSeed ? ReplayMatchKind.InvalidSeed : ReplayMatchKind.Separate)
                : ReplayDuplicateMatcher.Compare(e, game.Evidence, alias: true);
            if (game != null && reason == ReplayMatchKind.Exact)
            {
                var proposed = ReplayDuplicateMatcher.CompareHeaders(e, game.Evidence, Timing, alias: true);
                if (e.Source == GameStartTimeSource.ReplayHeader && game.Evidence.Source == e.Source
                    && e.Start != game.Evidence.Start)
                    logger.LogInformation("Different header estimates for {Hash} and {Origin}: {Measurement}",
                        e.Hash, game.Evidence.StartHash, Timing.Measure(e, game.Evidence));
                if (proposed != reason || !game.Fits(e, Timing.HeaderSeconds))
                {
                    logger.LogWarning("Conflicting starts for {Hash} and {Origin}: {Measurement}",
                        e.Hash, game.Evidence.StartHash, Timing.Measure(e, game.Evidence));
                    if (matching.MergeHeaders) reason = ReplayMatchKind.Conflict;
                }
            }
            if (reason is ReplayMatchKind.InvalidSeed or ReplayMatchKind.Conflict)
            {
                var key = FormattableString.Invariant($"{source}|{e.Hash}|{e.Seed}|{e.End.Ticks}|{e.Mode}|{e.Duration}");
                conflicts.Add(new()
                {
                    Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))),
                    ReplayHash = e.Hash, CanonicalHash = game?.Hash ?? e.Hash, Source = source,
                    IncomingSeed = e.Seed, StoredSeed = game?.Evidence.Seed, Gametime = e.End,
                    Reason = reason.ToString(), DetectedAt = DateTime.UtcNow
                });
                continue;
            }

            if (game == null) byHash[e.Hash] = game = new Game(e);
            game.Add(input);
        }

        async Task PersistConflicts()
        {
            if (conflicts.Count == 0) return;
            var keys = conflicts.Select(c => c.Fingerprint).ToArray();
            var known = await db.ReplayImportConflicts.Where(c => keys.Contains(c.Fingerprint))
                .Select(c => c.Fingerprint).ToHashSetAsync(token);
            db.ReplayImportConflicts.AddRange(conflicts.Where(c => known.Add(c.Fingerprint)));
            logger.LogWarning("Held {Count} replay conflicts for review from {Source}", conflicts.Count, source);
        }

        var games = byHash.Values.Distinct().ToList();
        int exact = games.Sum(g => g.Inputs.Count) - games.Count(g => g.Id == 0);
        var active = games.Where(g => g.Inputs.Count > 0).ToHashSet();
        // Compare all candidates before committing any cross-hash merge. A seedless
        // recording must never join two different seeds by transitive matching.
        var byCandidate = games.ToLookup(g => g.Evidence.Candidate);
        var bySeed = games.Where(g => g.Evidence.Seed.HasValue).ToLookup(g => (g.Evidence.Region, g.Evidence.Seed));
        IEnumerable<Game> Candidates(ReplayEvidence e) => byCandidate[e.Candidate].Union(bySeed[(e.Region, e.Seed)]);
        var edges = new Dictionary<Game, List<(Game Other, ReplayMatchKind Kind)>>();
        var counts = new Dictionary<ReplayMatchKind, int>();
        List<(Game Game, Game Other)> timingPairs = [];
        void Report(Game game, Game other, ReplayMatchKind kind)
        {
            counts[kind] = counts.GetValueOrDefault(kind) + 1;
            logger.LogInformation("Replay candidate {Kind} from {Source} between {Hash} and {OtherHash}",
                kind, source, game.Hash, other.Hash);
        }

        foreach (var game in active.Where(g => g.Id == 0))
        {
            var e = game.Evidence;
            foreach (var other in Candidates(e))
            {
                if (other.Id == 0 && string.CompareOrdinal(game.Hash, other.Hash) >= 0) continue;
                var baseline = ReplayDuplicateMatcher.Compare(e, other.Evidence);
                var proposed = ReplayDuplicateMatcher.CompareHeaders(e, other.Evidence, Timing);
                if (!other.Fits(e, Timing.HeaderSeconds) || !game.Fits(other.Evidence, Timing.HeaderSeconds))
                    proposed = ReplayMatchKind.InsufficientEvidence;
                if (baseline != ReplayMatchKind.Separate)
                    logger.LogInformation("Replay start {Hash} {Other} {Measurement} {Current} -> {Proposed}",
                        e.Hash, other.Hash, Timing.Measure(e, other.Evidence), baseline, proposed);
                var kind = matching.MergeHeaders ? proposed : baseline;
                if (kind == ReplayMatchKind.Separate) continue;
                if (kind == ReplayMatchKind.LegacyV2Timing) timingPairs.Add((game, other));
                else Report(game, other, kind);
                if (!kind.IsCandidate()) continue;
                if (!edges.ContainsKey(game)) edges[game] = [];
                if (!edges.ContainsKey(other)) edges[other] = [];
                edges[game].Add((other, kind));
                edges[other].Add((game, kind));
            }
        }

        foreach (var (game, other) in timingPairs)
        {
            // A stored partner may have another stored candidate, outside the new-upload edges.
            bool ambiguous = edges[game].Count != 1 || edges[other].Count != 1
                || (other.Id != 0 && Candidates(other.Evidence).Any(g => g.Id != 0 && g != other
                    && ReplayDuplicateMatcher.Compare(other.Evidence, g.Evidence).IsCandidate()));
            Report(game, other, ambiguous ? ReplayMatchKind.Ambiguous : ReplayMatchKind.LegacyV2Timing);
        }

        // A connected component is safe only when it is a clique. Include disabled
        // fallback edges in ambiguity detection, but never use them to link a group.
        HashSet<Game> visited = [];
        foreach (var root in edges.Keys)
        {
            if (!visited.Add(root)) continue;
            List<Game> group = [root];
            for (int i = 0; i < group.Count; i++)
                foreach (var edge in edges[group[i]])
                    if (visited.Add(edge.Other)) group.Add(edge.Other);

            bool enabled = group.All(g => edges[g].All(edge => edge.Kind switch
            {
                ReplayMatchKind.Seed when g.Evidence.Source == GameStartTimeSource.ReplayHeader
                    && edge.Other.Evidence.Source == GameStartTimeSource.ReplayHeader && matching.MergeHeaders => true,
                ReplayMatchKind.Seed => matching.MergeSeeded,
                ReplayMatchKind.Fallback => matching.MergeFallback && group.Count == 2,
                _ => false
            }));
            var starts = group.SelectMany(g => g.PriorStarts).ToArray();
            if (group.Count(g => g.Id != 0) > 1 || group.Any(g => edges[g].Count != group.Count - 1)
                || (group.Count > 2 && group.Any(g => edges[g].Any(e => e.Kind != ReplayMatchKind.Seed)))
                || (matching.MergeHeaders && starts.Length > 1 && (starts.Max() - starts.Min()).TotalSeconds > Timing.HeaderSeconds))
            {
                var hashesForReview = string.Join(",", group.Select(g => g.Hash).Order(StringComparer.Ordinal));
                logger.LogWarning("Ambiguous replay group held separately {Hashes}", hashesForReview);
                var storedChoices = group.Where(g => g.Id != 0).ToList();
                // Hold competing seeded claims. Seedless and V2 candidates retain
                // the existing policy of importing independently without aliases.
                if (storedChoices.Count > 1 && group.All(g => g.Evidence.Seed.HasValue))
                {
                    foreach (var claim in group.Where(g => g.Id == 0))
                    {
                        active.Remove(claim);
                        foreach (var candidate in storedChoices)
                            conflicts.Add(new()
                            {
                                Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                                    $"{source}|{claim.Hash}|{candidate.Hash}|ambiguous"))),
                                ReplayHash = claim.Hash, CanonicalHash = candidate.Hash, Source = source,
                                IncomingSeed = claim.Evidence.Seed, StoredSeed = candidate.Evidence.Seed,
                                Gametime = claim.Evidence.End, DetectedAt = DateTime.UtcNow, Reason = "Ambiguous"
                            });
                    }
                }
                continue;
            }
            if (!enabled) continue;
            var target = group.OrderByDescending(g => g.Id).ThenBy(g => g.Hash, StringComparer.Ordinal).First();
            foreach (var other in group.Where(g => g != target).OrderBy(g => g.Hash, StringComparer.Ordinal))
            {
                foreach (var input in other.Inputs) target.Add(input);
                active.Remove(other);
            }
            active.Add(target);
        }
        await PersistConflicts();
        logger.LogInformation("Replay matching {Source}: inputs {Inputs}, exact {Exact}, candidates {Counts}, ambiguous {Ambiguous}, accepted groups {Groups}",
            source, inputs.Count, exact,
            string.Join(", ", counts), edges.Count(x => x.Value.Count > 1), active.Count);
        return (active.ToList(), conflicts.Count);
    }
}
