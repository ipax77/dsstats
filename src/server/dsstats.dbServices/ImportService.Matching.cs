using dsstats.db;
using dsstats.shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace dsstats.dbServices;

public sealed record ReplayMatchingOptions(bool MergeSeeded = false, bool MergeFallback = false);
public sealed record ReplayImportReport(Dictionary<string, string> CanonicalHashes, int Conflicts);

public partial class ImportService
{
    private sealed record Recording(ReplayImportDto Import, ReplayEvidence Evidence);

    private sealed class Game(ReplayEvidence evidence, int id = 0)
    {
        public int Id { get; } = id;
        public string Hash { get; } = evidence.Hash;
        public ReplayEvidence Evidence { get; private set; } = evidence;
        public HashSet<string> KnownAliases { get; } = [];
        public List<Recording> Inputs { get; } = [];
        public Recording? Upgrade { get; private set; }

        public void Add(Recording recording)
        {
            Inputs.Add(recording);
            var seed = Evidence.Seed ?? recording.Evidence.Seed;
            if ((Id == 0 && Upgrade == null) || recording.Evidence.Duration > Evidence.Duration)
            {
                Upgrade = recording;
                Evidence = recording.Evidence with { Hash = Hash };
            }
            Evidence = Evidence with { Seed = seed };
        }
    }

    // A replay hash already commits to the ordered roster. Check the remaining
    // metadata and all enrichment paths before skipping a retry of an entire batch.
    private async Task<ReplayImportReport?> TryUnchangedBatch(DsstatsContext db,
        List<Recording> inputs, CancellationToken token)
    {
        var hashes = inputs.Select(x => x.Evidence.Hash).Distinct().ToArray();
        var rows = await db.Replays.AsNoTracking().Where(r => hashes.Contains(r.ReplayHash))
            .Select(r => new
            {
                r.ReplayHash, r.RandomSeed, r.RegionId, r.GameMode, r.TE, r.Duration,
                Playback = r.SpawnPlayback != null,
                Uploaders = r.Players.Where(p => p.IsUploader).Select(p => p.PlayerId).ToArray()
            }).ToDictionaryAsync(r => r.ReplayHash, token);
        if (rows.Count != hashes.Length) return null;
        foreach (var input in inputs)
        {
            var e = input.Evidence;
            var row = rows[e.Hash];
            if (e.InvalidSeed || row.RandomSeed is < 0 or > uint.MaxValue
                || (e.Seed.HasValue && e.Seed != row.RandomSeed)
                || e.Region != row.RegionId || e.Mode != row.GameMode
                || e.Title.EndsWith("TE", StringComparison.OrdinalIgnoreCase) != row.TE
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

        if (conflicts.Count > 0)
        {
            var keys = conflicts.Select(c => c.Fingerprint).ToArray();
            var known = await db.ReplayImportConflicts.Where(c => keys.Contains(c.Fingerprint))
                .Select(c => c.Fingerprint).ToHashSetAsync(token);
            db.ReplayImportConflicts.AddRange(conflicts.Where(c => known.Add(c.Fingerprint)));
            logger.LogWarning("Held {Count} replay conflicts for review from {Source}", conflicts.Count, source);
        }

        var games = byHash.Values.Distinct().ToList();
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
                var kind = ReplayDuplicateMatcher.Compare(e, other.Evidence);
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

        foreach (var (game, choices) in edges)
        {
            if (choices.Count != 1 || game.Id != 0) continue;
            var (other, kind) = choices[0];
            if (edges[other].Count != 1 || (other.Id == 0 && string.CompareOrdinal(game.Hash, other.Hash) < 0))
                continue;
            // V2 timing evidence is observation-only, even when fallback merging is enabled.
            bool merge = kind switch
            {
                ReplayMatchKind.Seed => matching!.MergeSeeded,
                ReplayMatchKind.Fallback => matching!.MergeFallback,
                _ => false
            };
            if (!merge) continue;
            foreach (var recording in game.Inputs) other.Add(recording);
            active.Remove(game);
            active.Add(other);
        }
        logger.LogInformation("Replay matching {Source}: inputs {Inputs}, exact {Exact}, candidates {Counts}, ambiguous {Ambiguous}, accepted groups {Groups}",
            source, inputs.Count, inputs.Count - conflicts.Count - games.Count(g => g.Id == 0),
            string.Join(", ", counts), edges.Count(x => x.Value.Count > 1), active.Count);
        return (active.ToList(), conflicts.Count);
    }
}
